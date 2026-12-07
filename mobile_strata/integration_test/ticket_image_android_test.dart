import 'dart:io';
import 'dart:ui' as ui;

import 'package:flutter_test/flutter_test.dart';
import 'package:integration_test/integration_test.dart';
import 'package:image_picker/image_picker.dart';
import 'package:material_ui/material_ui.dart';
import 'package:strata_driver/data/device_services.dart';
import 'package:strata_driver/data/driver_repository_impl.dart';
import 'package:strata_driver/app.dart';
import 'package:strata_driver/features/jobs/driver_view_model.dart';
import 'package:strata_driver/presentation/ticket_screen.dart';

import '../test/repository_test.dart' show MemoryStore, FakeApi;

class FixturePicker extends ImagePicker {
  FixturePicker(this.file);
  final XFile file;
  final sources = <ImageSource>[];
  @override
  Future<XFile?> pickImage({
    required ImageSource source,
    double? maxWidth,
    double? maxHeight,
    int? imageQuality,
    CameraDevice preferredCameraDevice = CameraDevice.rear,
    bool requestFullMetadata = true,
  }) async {
    sources.add(source);
    return file;
  }
}

Future<File> fixture() async {
  final recorder = ui.PictureRecorder();
  final canvas = ui.Canvas(recorder);
  canvas.drawColor(const ui.Color(0xFFFFFFFF), ui.BlendMode.src);
  const lines = [
    'HEIDELBERG MATERIALS',
    'BOL 1975358999',
    '12/5/2026',
    'Time Out: 7:23 AM',
    'Product: MAN SAND',
    'Pounds Tons',
    'Gross 83620 41.81',
    'Tare 28820 14.41',
    'Net 54800 27.40',
  ];
  for (var i = 0; i < lines.length; i++) {
    final paragraph =
        (ui.ParagraphBuilder(ui.ParagraphStyle(fontSize: 46))
              ..pushStyle(
                ui.TextStyle(color: const ui.Color(0xFF000000), fontSize: 46),
              )
              ..addText(lines[i]))
            .build()
          ..layout(const ui.ParagraphConstraints(width: 1050));
    canvas.drawParagraph(paragraph, ui.Offset(45, 70 + i * 105.0));
  }
  final image = await recorder.endRecording().toImage(1140, 1140);
  final data = await image.toByteData(format: ui.ImageByteFormat.png);
  final file = File('${Directory.systemTemp.path}/strata-ocr-fixture.png');
  await file.writeAsBytes(data!.buffer.asUint8List());
  image.dispose();
  return file;
}

void main() {
  IntegrationTestWidgetsFlutterBinding.ensureInitialized();
  testWidgets(
    'Native Android OCR keeps the image and populates the ticket form',
    (tester) async {
      final file = await fixture();
      const nativePicker = bool.fromEnvironment('NATIVE_PICKER');
      final picker = nativePicker
          ? ImagePicker()
          : FixturePicker(XFile(file.path));
      final device = NativeDeviceServices(picker: picker);
      final api = FakeApi();
      final repository = DriverRepositoryImpl(api, MemoryStore());
      await repository.connect(
        'https://dispatch.example.com/dispatch-driver/1234567890abcdef1234567890abcdef',
      );
      final driver = DriverViewModel(repository, device);
      await driver.initialize();
      await tester.pumpWidget(StrataApp(driver));
      await tester.pumpAndSettle();
      await tester.tap(find.text('Test job').first);
      await tester.pumpAndSettle();
      await tester.tap(find.text('New Ticket'));
      await tester.pumpAndSettle();
      final model = tester
          .widget<TicketScreen>(find.byType(TicketScreen))
          .model;
      await tester.tap(find.text('Choose from Gallery'));
      await tester.pumpAndSettle(const Duration(milliseconds: 100));
      for (var i = 0; i < 360 && model.busy; i++) {
        await tester.pump(const Duration(milliseconds: 500));
      }
      expect(model.error, isNull);
      expect(model.photo, isNotNull);
      expect(model.photo!.ocrText.replaceAll(' ', ''), contains('1975358999'));
      expect(model.suggestions!.number, '1975358999');
      expect(model.suggestions!.grossLb, 83620);
      expect(model.suggestions!.tareLb, 28820);
      expect(model.suggestions!.material, 'MAN SAND');
      expect(model.suggestions!.date, '2026-12-05');
      expect(model.suggestions!.time, '07:23', reason: model.photo!.ocrText);
      expect(
        model.suggestions!.tons,
        closeTo(27.4, .001),
        reason: model.photo!.ocrText,
      );
      expect(find.text('1975358999'), findsOneWidget);
      expect(find.text('27.400'), findsOneWidget);
      if (picker is FixturePicker) {
        expect(picker.sources.single, ImageSource.gallery);
      }
      expect(find.byType(Image), findsOneWidget);
      await driver.refresh();
      ModalRoute.of(tester.element(find.byType(TicketScreen)))!
          .changedExternalState();
      await tester.pumpAndSettle();
      expect(
        tester.widget<TicketScreen>(find.byType(TicketScreen)).model,
        same(model),
      );
      expect(find.text('1975358999'), findsOneWidget);
      if (nativePicker) {
        final galleryPhoto = model.photo;
        await tester.tap(find.text('Take Photo / Retake'));
        await tester.pumpAndSettle();
        await tester.tap(find.text('Reemplazar'));
        await tester.pumpAndSettle(const Duration(milliseconds: 100));
        for (var i = 0; i < 360 && model.busy; i++) {
          await tester.pump(const Duration(milliseconds: 500));
        }
        expect(model.error, isNull);
        expect(model.photo, isNotNull);
        expect(identical(model.photo, galleryPhoto), isFalse);
        expect(model.photo!.bytes, isNotEmpty);
        expect(find.byType(Image), findsOneWidget);
      }
      await tester.pumpWidget(const SizedBox.shrink());
      driver.dispose();
      api.close();
    },
  );
}
