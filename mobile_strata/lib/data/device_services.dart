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
        'camera_access_denied' => 'Android did not allow camera access. Enable it in TERVOX Driver settings.',
        'photo_access_denied' => 'Android did not allow access to the selected image. Select it again.',
        'already_active' =>
          'An image picker is already open. Close it before trying again.',
        'no_available_camera' => 'Android cannot find an available camera app.',
        _ => 'Android could not return the image (${e.code}). Select it again.',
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
      throw const AppFailure('The image must be 8 MB or smaller.');
    }
    final bytes = await selected.readAsBytes();
    final mime = _mime(bytes);
    if (mime == null) {
      throw const AppFailure(
        'Use a JPEG, PNG or WebP image. If it is HEIC, take a new photo.',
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
      final orderedValues = TicketParser.parse(raw);
      final originalValues = TicketParser.parse(recognized.text);
      int score(TicketSuggestions values) =>
          (values.number == null ? 0 : 1) + (values.tons == null ? 0 : 1);
      if (score(originalValues) > score(orderedValues)) raw = recognized.text;
    } on TimeoutException {
      ocrError = 'The photo is loaded, but reading took too long. You can select it again or fill in the details manually.';
    } on PlatformException catch (e) {
      ocrError =
          'The photo is loaded. Android could not read the ticket (${e.code}); check the image and fill in the details.';
    } catch (_) {
      ocrError = 'The photo is loaded, but automatic reading could not be completed. Check the image and fill in the details.';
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
      throw const AppFailure('Turn on phone location.');
    }
    var permission = await Geolocator.checkPermission();
    if (permission == LocationPermission.denied) {
      permission = await Geolocator.requestPermission();
    }
    if (permission == LocationPermission.denied ||
        permission == LocationPermission.deniedForever) {
      throw const AppFailure(
        'Allow location access in the phone settings to share it.',
      );
    }
  }

  DeviceFix _fix(Position p) {
    if (p.isMocked) {
      throw const AppFailure('Simulated location cannot be recorded.');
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
          notificationTitle: 'TERVOX Driver',
          notificationText: 'Sharing job location. Stop GPS from the app.',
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
