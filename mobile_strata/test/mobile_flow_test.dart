import 'dart:async';
import 'dart:convert';
import 'dart:io';
import 'dart:ui' as ui;

import 'package:flutter/rendering.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:material_ui/material_ui.dart';
import 'package:strata_driver/app.dart';
import 'package:strata_driver/data/driver_repository_impl.dart';
import 'package:strata_driver/features/jobs/driver_view_model.dart';
import 'package:strata_driver/domain/models.dart';
import 'package:strata_driver/presentation/ticket_screen.dart';

import 'repository_test.dart' show MemoryStore, FakeApi;
import 'view_model_test.dart' show FakeDevice;

class StartedJobApi extends FakeApi {
  @override
  Future<Json> call(JobLink link, {String path = '', Json? body}) async {
    final data = await super.call(link, path: path, body: body);
    (data['job'] as Json)['status'] = 'In progress';
    return data;
  }
}

class PendingPhotoDevice extends FakeDevice {
  final selected = Completer<PickedTicketPhoto?>();
  @override
  Future<PickedTicketPhoto?> pickTicket({
    required bool camera,
    void Function(PickedTicketPhoto photo)? onImageLoaded,
  }) async {
    final photo = await selected.future;
    if (photo != null) onImageLoaded?.call(photo);
    return photo;
  }
}

void main() {
  for (final camera in [true, false]) {
    testWidgets(
      'Real navigation preserves ${camera ? 'camera' : 'gallery'} capture across resume and route rebuild',
      (tester) async {
        final api = StartedJobApi(), device = PendingPhotoDevice();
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
        final capture = tester
            .widget<TicketScreen>(find.byType(TicketScreen))
            .model;
        await tester.tap(
          find.text(camera ? 'Take Photo / Retake' : 'Choose from Gallery'),
        );
        await tester.pump();
        tester.binding.handleAppLifecycleStateChanged(
          AppLifecycleState.inactive,
        );
        tester.binding.handleAppLifecycleStateChanged(
          AppLifecycleState.resumed,
        );
        await driver.refresh();
        // Android can rebuild this route when returning from another activity.
        final context = tester.element(find.byType(TicketScreen));
        ModalRoute.of(context)!.changedExternalState();
        await tester.pump();
        expect(
          tester.widget<TicketScreen>(find.byType(TicketScreen)).model,
          same(capture),
        );
        final photo = PickedTicketPhoto(
          bytes: base64Decode(
            'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=',
          ),
          mime: 'image/png',
          ocrText: 'BOL 1975358999\nNet 27.40 Tons',
        );
        device.selected.complete(photo);
        await tester.pumpAndSettle();
        expect(capture.photo, same(photo));
        expect(find.byType(Image), findsOneWidget);
        await tester.scrollUntilVisible(
          find.byWidgetPredicate(
            (w) => w is TextField && w.controller?.text == '27.400',
          ),
          180,
          scrollable: find.byType(Scrollable).first,
        );
        expect(capture.suggestions!.number, '1975358999');
        expect(
          find.byWidgetPredicate(
            (w) => w is TextField && w.controller?.text == '27.400',
          ),
          findsOneWidget,
        );
        await driver.refresh();
        ModalRoute.of(tester.element(find.byType(TicketScreen)))!
            .changedExternalState();
        await tester.pumpAndSettle();
        expect(
          tester.widget<TicketScreen>(find.byType(TicketScreen)).model.photo,
          same(photo),
        );
        expect(tester.takeException(), isNull);
        await tester.pumpWidget(const SizedBox.shrink());
        driver.dispose();
        api.close();
      },
    );
  }
  testWidgets('Phone navigation opens job, ticket form and all driver tabs', (
    tester,
  ) async {
    if (const bool.fromEnvironment('WRITE_PREVIEWS')) {
      await tester.runAsync(() async {
        final fonts = Directory(
          '${File(Platform.resolvedExecutable).parent.parent.parent.path}/material_fonts',
        );
        for (final entry in {
          'Roboto': 'roboto-regular.ttf',
          'MaterialIcons': 'materialicons-regular.otf',
        }.entries) {
          final bytes = await File('${fonts.path}/${entry.value}')
              .readAsBytes();
          final loader = FontLoader(entry.key)
            ..addFont(Future.value(ByteData.sublistView(bytes)));
          await loader.load();
        }
      });
    }
    tester.view.physicalSize = const Size(390, 844);
    tester.view.devicePixelRatio = 1;
    addTearDown(tester.view.resetPhysicalSize);
    addTearDown(tester.view.resetDevicePixelRatio);
    final api = StartedJobApi();
    final repository = DriverRepositoryImpl(api, MemoryStore());
    await repository.connect(
      'https://dispatch.example.com/dispatch-driver/1234567890abcdef1234567890abcdef',
    );
    final model = DriverViewModel(repository, FakeDevice());
    await model.initialize();
    const previewKey = ValueKey('mobile-preview');
    await tester.pumpWidget(
      RepaintBoundary(key: previewKey, child: StrataApp(model)),
    );
    await tester.pumpAndSettle();
    for (final label in ['History', 'Timesheets', 'Settings', 'Jobs']) {
      await tester.tap(find.text(label).last);
      await tester.pumpAndSettle();
      expect(tester.takeException(), isNull);
    }
    await tester.tap(find.text('Test job').first);
    await tester.pumpAndSettle();
    await tester.scrollUntilVisible(
      find.text('New Ticket'),
      300,
      scrollable: find.byType(Scrollable).first,
    );
    await tester.tap(find.text('New Ticket'));
    await tester.pumpAndSettle();
    expect(find.text('Capture your ticket'), findsOneWidget);
    expect(find.text('Take Photo / Retake'), findsOneWidget);
    expect(tester.takeException(), isNull);
    if (const bool.fromEnvironment('WRITE_PREVIEWS')) {
      await tester.runAsync(() async {
        final boundary = tester.renderObject<RenderRepaintBoundary>(
          find.byKey(previewKey),
        );
        final image = await boundary.toImage();
        final data = await image.toByteData(format: ui.ImageByteFormat.png);
        final target = File('docs/new-ticket-preview.png');
        await target.parent.create(recursive: true);
        await target.writeAsBytes(data!.buffer.asUint8List());
        image.dispose();
      });
    }
    await tester.scrollUntilVisible(
      find.text('Submit Ticket'),
      450,
      scrollable: find.byType(Scrollable).first,
    );
    await tester.tap(find.text('Submit Ticket'));
    await tester.pumpAndSettle();
    expect(await repository.pending(), isEmpty);
    expect(tester.takeException(), isNull);
    await tester.pumpWidget(const SizedBox.shrink());
    model.dispose();
    api.close();
  });
}
