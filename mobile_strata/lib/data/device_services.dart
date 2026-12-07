import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:flutter/services.dart';
import 'package:geolocator/geolocator.dart';
import 'package:google_mlkit_text_recognition/google_mlkit_text_recognition.dart';
import 'package:image_picker/image_picker.dart';

import '../core/app_config.dart';
import '../domain/driver_repository.dart';
import '../domain/models.dart';
import '../domain/ticket_parser.dart';

class NativeDeviceServices implements DeviceServices {
  NativeDeviceServices({ImagePicker? picker})
    : _picker = picker ?? ImagePicker();
  final ImagePicker _picker;
  @override
  Future<PickedTicketPhoto?> pickTicket({
    required bool camera,
    void Function(PickedTicketPhoto photo)? onImageLoaded,
  }) async {
    XFile? selected;
    try {
      selected = await _picker.pickImage(
        source: camera ? ImageSource.camera : ImageSource.gallery,
        imageQuality: 88,
        maxWidth: 2400,
        maxHeight: 3200,
        requestFullMetadata: false,
      );
    } on PlatformException catch (e) {
      throw AppFailure(switch (e.code) {
        'camera_access_denied' => 'Android no autorizó la cámara. Habilítala en los ajustes de STRATA Driver.',
        'photo_access_denied' => 'Android no autorizó el acceso a la imagen seleccionada. Selecciónala de nuevo.',
        'already_active' => 'Ya hay una selección de imagen abierta. Ciérrala antes de volver a intentarlo.',
        'no_available_camera' =>
          'Android no encuentra una aplicación de cámara disponible.',
        _ =>
          'Android no pudo devolver la imagen (${e.code}). Vuelve a seleccionarla.',
      });
    }
    if (selected == null) return null;
    return readPicked(selected, onImageLoaded: onImageLoaded);
  }

  @override
  Future<PickedTicketPhoto?> recoverLostImage() async {
    if (defaultTargetPlatform != TargetPlatform.android) return null;
    final lost = await _picker.retrieveLostData();
    if (lost.isEmpty || lost.files?.isEmpty != false) return null;
    return readPicked(lost.files!.first);
  }

  Future<PickedTicketPhoto> readPicked(
    XFile selected, {
    void Function(PickedTicketPhoto photo)? onImageLoaded,
  }) async {
    if (await selected.length() > AppConfig.maxPhotoBytes) {
      throw const AppFailure('La imagen debe pesar como máximo 8 MB.');
    }
    final bytes = await selected.readAsBytes();
    final mime = _mime(bytes);
    if (mime == null) {
      throw const AppFailure(
        'Utiliza una imagen JPEG, PNG o WebP. Si es HEIC, toma una nueva foto.',
      );
    }
    // Return the preview to the screen before ML Kit initializes or processes.
    onImageLoaded?.call(
      PickedTicketPhoto(bytes: bytes, mime: mime, ocrText: ''),
    );
    String raw = '';
    String? ocrError;
    final recognizer = TextRecognizer(script: TextRecognitionScript.latin);
    try {
      final recognized = await recognizer
          .processImage(InputImage.fromFilePath(selected.path))
          .timeout(const Duration(seconds: 45));
      final ordered = TicketParser.orderOcrLines(
        recognized.blocks
            .expand((block) => block.lines)
            .map(
              (line) => (
                text: line.text,
                left: line.boundingBox.left,
                top: line.boundingBox.top,
                height: line.boundingBox.height,
              ),
            ),
      );
      raw = ordered.isEmpty ? recognized.text : ordered;
    } on TimeoutException {
      ocrError = 'La foto está cargada, pero la lectura tardó demasiado. Puedes volver a seleccionarla o completar los datos manualmente.';
    } on PlatformException catch (e) {
      ocrError =
          'La foto está cargada. Android no pudo leer el ticket (${e.code}); revisa la imagen y completa los datos.';
    } catch (_) {
      ocrError = 'La foto está cargada, pero no se pudo completar la lectura automática. Revisa la imagen y completa los datos.';
    } finally {
      // Cleanup failures must never discard a successfully selected photo.
      try {
        await recognizer.close().timeout(const Duration(seconds: 5));
      } catch (_) {
        /* The selected image and any extracted text remain usable. */
      }
    }
    raw = raw.replaceAll(RegExp(r'[\x00-\x08\x0B\x0C\x0E-\x1F]'), '');
    if (raw.length > 30000) raw = raw.substring(0, 30000);
    return PickedTicketPhoto(
      bytes: bytes,
      mime: mime,
      ocrText: raw,
      ocrError: ocrError,
    );
  }

  String? _mime(Uint8List b) {
    if (b.length >= 3 && b[0] == 255 && b[1] == 216 && b[2] == 255) {
      return 'image/jpeg';
    }
    if (b.length >= 8 &&
        listEquals(b.sublist(0, 8), [137, 80, 78, 71, 13, 10, 26, 10])) {
      return 'image/png';
    }
    if (b.length >= 12 &&
        String.fromCharCodes(b.sublist(0, 4)) == 'RIFF' &&
        String.fromCharCodes(b.sublist(8, 12)) == 'WEBP') {
      return 'image/webp';
    }
    return null;
  }

  Future<void> _permission() async {
    if (!await Geolocator.isLocationServiceEnabled()) {
      throw const AppFailure('Activa la ubicación del teléfono.');
    }
    var permission = await Geolocator.checkPermission();
    if (permission == LocationPermission.denied) {
      permission = await Geolocator.requestPermission();
    }
    if (permission == LocationPermission.denied ||
        permission == LocationPermission.deniedForever) {
      throw const AppFailure(
        'Autoriza la ubicación en los ajustes del teléfono para compartirla.',
      );
    }
  }

  DeviceFix _fix(Position p) {
    if (p.isMocked) {
      throw const AppFailure('La ubicación simulada no se puede registrar.');
    }
    return DeviceFix(
      latitude: p.latitude,
      longitude: p.longitude,
      accuracy: p.accuracy,
      capturedAt: p.timestamp,
      speed: p.speed >= 0 ? p.speed : null,
    );
  }

  @override
  Future<DeviceFix> currentLocation() async {
    await _permission();
    return _fix(
      await Geolocator.getCurrentPosition(
        locationSettings: const LocationSettings(
          accuracy: LocationAccuracy.high,
          timeLimit: Duration(seconds: 20),
        ),
      ),
    );
  }

  @override
  Stream<DeviceFix> locations() async* {
    await _permission();
    // Start explicitly from the visible screen. Never start GPS at app launch.
    final LocationSettings settings;
    if (defaultTargetPlatform == TargetPlatform.android) {
      settings = AndroidSettings(
        accuracy: LocationAccuracy.high,
        distanceFilter: 10,
        intervalDuration: const Duration(seconds: 15),
        foregroundNotificationConfig: const ForegroundNotificationConfig(
          notificationTitle: 'STRATA Driver',
          notificationText: 'Compartiendo ubicación del trabajo. Detén el GPS desde la aplicación.',
          enableWakeLock: true,
        ),
      );
    } else {
      settings = AppleSettings(
        accuracy: LocationAccuracy.high,
        distanceFilter: 10,
        activityType: ActivityType.automotiveNavigation,
        pauseLocationUpdatesAutomatically: false,
        showBackgroundLocationIndicator: true,
        allowBackgroundLocationUpdates: true,
      );
    }
    yield* Geolocator.getPositionStream(locationSettings: settings).map(_fix);
  }
}
