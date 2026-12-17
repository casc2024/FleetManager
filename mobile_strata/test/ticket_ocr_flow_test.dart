import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';
import 'package:material_ui/material_ui.dart';
import 'package:strata_driver/data/driver_repository_impl.dart';
import 'package:strata_driver/domain/models.dart';
import 'package:strata_driver/features/tickets/ticket_view_model.dart';
import 'package:strata_driver/presentation/ticket_screen.dart';

import 'repository_test.dart' show FakeApi, MemoryStore;
import 'view_model_test.dart' show FakeDevice;

void main() {
  test(
    'One queued ticket occupies the only assigned load while offline',
    () async {
      final api = FakeApi(),
          repository = DriverRepositoryImpl(api, MemoryStore()),
          device = FakeDevice();
      final session = DriverSession(
        id: 'offline-job',
        link: JobLink(
          origin: Uri.parse('https://dispatch.example.com'),
          token: '1234567890abcdef1234567890abcdef',
        ),
        label: 'Driver',
      );
      final job = AssignedJob(
        sessionId: session.id,
        job: {'id': 1, 'status': 'In progress', 'plannedLoads': 1},
        order: {'requestedLoads': 9},
        tickets: [],
        messages: [],
        fetchedAt: DateTime.now(),
      );
      await repository.queueTicket(session, {
        'jobId': 1,
        'ticketNumber': 'EXISTING',
        'netTons': 23.93,
      });
      final model = TicketViewModel(repository, device, session, job);
      expect(await model.save(ticketNumber: 'SECOND', tons: '20'), isFalse);
      expect(model.error, contains('pending submissions'));
      expect((await repository.pending()).length, 1);
      model.dispose();
      api.close();
    },
  );

  for (final camera in [true, false]) {
    testWidgets(
      'Rosser photo automatically fills only ticket and net tons from ${camera ? 'camera' : 'gallery'}',
      (tester) async {
        final api = FakeApi(),
            device = FakeDevice(),
            repository = DriverRepositoryImpl(api, MemoryStore());
        final session = DriverSession(
          id: 'fixture',
          link: JobLink(
            origin: Uri.parse('https://dispatch.example.com'),
            token: '1234567890abcdef1234567890abcdef',
          ),
          label: 'Driver',
        );
        final job = AssignedJob(
          sessionId: session.id,
          job: {'id': 1, 'status': 'In progress'},
          order: {'name': 'Test job'},
          tickets: [],
          messages: [],
          fetchedAt: DateTime.now(),
        );
        device.next = PickedTicketPhoto(
          bytes: base64Decode(
            'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jRZkAAAAASUVORK5CYII=',
          ),
          mime: 'image/png',
          ocrText: 'BOL 1962573648\n10/29/2026\nTime Out: 10:15\nPounds Tons\nGross 78280 39.14\nTare 30420 15.21\nNet 47860 23.93\n23.93 Ton',
        );
        final model = TicketViewModel(repository, device, session, job);
        await tester.pumpWidget(MaterialApp(home: TicketScreen(model)));
        await tester.pumpAndSettle();
        await tester.tap(
          find.text(camera ? 'Take Photo / Retake' : 'Choose from Gallery'),
        );
        await tester.pumpAndSettle();
        await tester.scrollUntilVisible(
          find.byWidgetPredicate(
            (w) => w is TextField && w.controller?.text == '1962573648',
          ),
          180,
          scrollable: find.byType(Scrollable).first,
        );
        expect(
          find.byWidgetPredicate(
            (w) => w is TextField && w.controller?.text == '1962573648',
          ),
          findsOneWidget,
        );
        expect(
          find.byWidgetPredicate(
            (w) => w is TextField && w.controller?.text == '23.930',
          ),
          findsOneWidget,
        );
        expect(
          find.byWidgetPredicate(
            (w) =>
                w is TextField &&
                [
                  '78280.0',
                  '30420.0',
                  '10/29/2026',
                  '10:15',
                ].contains(w.controller?.text),
          ),
          findsNothing,
        );
        expect(model.verified, isFalse);
        expect(model.photo, isNotNull);
        await tester.pumpWidget(const SizedBox());
        api.close();
      },
    );
  }
}
