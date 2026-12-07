import 'dart:async';
import 'dart:io';

import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:image_picker/image_picker.dart';
import 'package:strata_driver/core/app_config.dart';
import 'package:strata_driver/data/device_services.dart';
import 'package:strata_driver/domain/models.dart';

class ReturningPicker extends ImagePicker {
  ReturningPicker(this.file, {this.failure});
  final XFile? file;
  final PlatformException? failure;
  @override
  Future<XFile?> pickImage({
    required ImageSource source,
    double? maxWidth,
    double? maxHeight,
    int? imageQuality,
    CameraDevice preferredCameraDevice = CameraDevice.rear,
    bool requestFullMetadata = true,
  }) async {
    if (failure != null) throw failure!;
    return file;
  }
}

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  const channel = MethodChannel('google_mlkit_text_recognizer');
  final messenger =
      TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger;
  late Directory dir;
  late XFile file;
  setUp(() async {
    dir = await Directory.systemTemp.createTemp('strata-image-test-');
    final image = File('${dir.path}/ticket.jpg');
    await image.writeAsBytes([255, 216, 255, 0]);
    file = XFile(image.path);
  });
  tearDown(() async {
    messenger.setMockMethodCallHandler(channel, null);
    await dir.delete(recursive: true);
  });
  test(
    'Photo preview arrives before OCR and recognizer cleanup cannot discard it',
    () async {
      final started = Completer<void>(),
          finish = Completer<Map<String, dynamic>>();
      messenger.setMockMethodCallHandler(channel, (call) async {
        if (call.method == 'vision#startTextRecognizer') {
          started.complete();
          return finish.future;
        }
        throw PlatformException(code: 'close_failed');
      });
      PickedTicketPhoto? preview;
      final pending = NativeDeviceServices(picker: ReturningPicker(file))
          .pickTicket(camera: true, onImageLoaded: (photo) => preview = photo);
      await started.future;
      expect(preview, isNotNull);
      expect(preview!.bytes, isNotEmpty);
      finish.complete({'text': 'BOL 1975358999', 'blocks': <Object>[]});
      final result = await pending;
      expect(result!.ocrText, 'BOL 1975358999');
      expect(result.ocrError, isNull);
    },
  );
  test('OCR and cleanup failures keep the photo and provide a readable explanation', () async {
    messenger.setMockMethodCallHandler(channel, (call) async {
      throw PlatformException(code: 'ocr_failed');
    });
    final result = await NativeDeviceServices(picker: ReturningPicker(file))
        .pickTicket(camera: false);
    expect(result, isNotNull);
    expect(result!.bytes, isNotEmpty);
    expect(result.ocrText, isEmpty);
    expect(result.ocrError, contains('ocr_failed'));
  });
  test(
    'Android picker error is distinguishable from cancelling selection',
    () async {
      final device = NativeDeviceServices(
        picker: ReturningPicker(
          null,
          failure: PlatformException(code: 'no_available_camera'),
        ),
      );
      await expectLater(
        device.pickTicket(camera: true),
        throwsA(
          isA<AppFailure>().having(
            (e) => e.message,
            'message',
            contains('cámara disponible'),
          ),
        ),
      );
      expect(
        await NativeDeviceServices(picker: ReturningPicker(null))
            .pickTicket(camera: false),
        isNull,
      );
    },
  );
}
