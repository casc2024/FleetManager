import 'dart:typed_data';

import 'package:material_ui/material_ui.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:strata_driver/app.dart';
import 'package:strata_driver/core/app_config.dart';
import 'package:strata_driver/data/driver_repository_impl.dart';
import 'package:strata_driver/domain/driver_repository.dart';
import 'package:strata_driver/domain/models.dart';
import 'package:strata_driver/features/jobs/driver_view_model.dart';
import 'package:strata_driver/features/tickets/ticket_view_model.dart';

import 'repository_test.dart' show MemoryStore, FakeApi;

class FakeDevice implements DeviceServices {
  PickedTicketPhoto? next;
  @override
  Future<PickedTicketPhoto?> pickTicket({
    required bool camera,
    void Function(PickedTicketPhoto photo)? onImageLoaded,
  }) async {
    if (next != null) onImageLoaded?.call(next!);
    return next;
  }

  @override
  Future<PickedTicketPhoto?> recoverLostImage() async => null;
  @override
  Future<DeviceFix> currentLocation() async =>
      throw const AppFailure('GPS not permitted');
  @override
  Stream<DeviceFix> locations() => const Stream.empty();
}

void main() {
  test(
    'Cancelling image selection preserves the previous photo and verification',
    () async {
      final api = FakeApi(), device = FakeDevice();
      final repository = DriverRepositoryImpl(api, MemoryStore());
      final session = await repository.connect(
        'https://dispatch.example.com/dispatch-driver/1234567890abcdef1234567890abcdef',
      );
      final model = TicketViewModel(
        repository,
        device,
        session,
        await repository.load(session),
      );
      device.next = PickedTicketPhoto(
        bytes: Uint8List.fromList([255, 216, 255]),
        mime: 'image/jpeg',
        ocrText: 'BOL 1975358999',
      );
      await model.pick(camera: true);
      model.confirm(true);
      final previous = model.photo;
      device.next = null;
      await model.pick(camera: false);
      expect(identical(model.photo, previous), isTrue);
      expect(model.verified, isTrue);
      expect(model.notice, contains('Listo'));
      expect(model.error, isNull);
      expect(model.busy, isFalse);
      model.dispose();
      api.close();
    },
  );
  test(
    'Failed status change remains visible and does not change cached job',
    () async {
      final api = FakeApi();
      final repository = DriverRepositoryImpl(api, MemoryStore());
      await repository.connect(
        'https://dispatch.example.com/dispatch-driver/1234567890abcdef1234567890abcdef',
      );
      final model = DriverViewModel(repository, FakeDevice());
      await model.initialize();
      api.failure = const AppFailure('No connection', retryable: true);
      await model.transition(model.jobs.single);
      expect(model.error, 'No connection');
      expect(model.jobs.single.status, 'Accepted');
      model.dispose();
      api.close();
    },
  );
  test('Ticket requires original photo, matching weights and explicit verification', () async {
    final api = FakeApi(), store = MemoryStore(), device = FakeDevice();
    final repository = DriverRepositoryImpl(api, store);
    final session = await repository.connect(
      'https://dispatch.example.com/dispatch-driver/1234567890abcdef1234567890abcdef',
    );
    final model = TicketViewModel(
      repository,
      device,
      session,
      await repository.load(session),
    );
    expect(await model.save(ticketNumber: 'BOL-42', tons: '27.4'), isFalse);
    device.next = PickedTicketPhoto(
      bytes: Uint8List.fromList([255, 216, 255]),
      mime: 'image/jpeg',
      ocrText: 'BOL 1975358999',
    );
    await model.pick(camera: true);
    expect(await model.save(ticketNumber: 'BOL-42', tons: '27.4'), isFalse);
    model.confirm(true);
    expect(
      await model.save(
        ticketNumber: 'BOL-42',
        tons: '28',
        gross: '83620',
        tare: '28820',
      ),
      isFalse,
    );
    expect(
      await model.save(
        ticketNumber: 'BOL-42',
        tons: '27.4',
        gross: '83620',
        tare: '28820',
      ),
      isTrue,
    );
    expect(
      (await repository.pending()).single.body.containsKey('photoBase64'),
      isFalse,
    );
    expect(store.rows.keys.any((key) => key.startsWith('photo:')), isTrue);
    await repository.synchronize();
    expect(api.calls.single['photoBase64'], isNotEmpty);
    expect(store.rows.keys.any((key) => key.startsWith('photo:')), isFalse);
    model.dispose();
    api.close();
  });
  testWidgets('App opens Jobs without asking for a link for each order', (
    tester,
  ) async {
    final api = FakeApi();
    final model = DriverViewModel(
      DriverRepositoryImpl(api, MemoryStore()),
      FakeDevice(),
    );
    await model.initialize();
    await tester.pumpWidget(StrataApp(model));
    await tester.pumpAndSettle();
    expect(find.text('STRATA Driver'), findsWidgets);
    expect(find.byType(TextField), findsNothing);
    expect(find.text('Jobs'), findsWidgets);
    expect(find.text('Conectar trabajo'), findsNothing);
    await tester.pumpWidget(const SizedBox.shrink());
    model.dispose();
    api.close();
  });
}
