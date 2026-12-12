import 'package:flutter_test/flutter_test.dart';
import 'package:material_ui/material_ui.dart';
import 'package:strata_driver/app.dart';
import 'package:strata_driver/features/jobs/driver_view_model.dart';
import 'package:strata_driver/data/driver_repository_impl.dart';
import 'package:strata_driver/domain/models.dart';
import 'package:strata_driver/features/notifications/driver_notifications.dart';
import 'package:strata_driver/core/app_config.dart';

import 'repository_test.dart' show MemoryStore, FakeApi;
import 'notifications_test.dart' show FakeNotices;
import 'view_model_test.dart' show FakeDevice;

class InteractiveAssignmentApi extends AssignmentApi {
  var status = 'Sent';
  @override
  Future<Json> call(JobLink link, {String path = '', Json? body}) async {
    if (body?['status'] != null) status = body!['status'].toString();
    final result = await super.call(link, path: path, body: body);
    result['job'] = <String, dynamic>{'id': 7, 'status': status};
    return result;
  }
}

class AssignmentApi extends FakeApi {
  final assigned = <Json>[];
  int? revokeStatus;
  @override
  Future<Json> driverCall(
    Uri origin, {
    required String path,
    String? credential,
    Json? body,
  }) async {
    if (path == '/revoke' && revokeStatus != null) {
      throw AppFailure(
        'fixture revoke failure',
        statusCode: revokeStatus,
        retryable: revokeStatus! >= 500,
      );
    }
    driverCalls.add({'path': path, 'credential': credential, 'body': body});
    if (path == '/pair') {
      return {
        'deviceId': 'device-a',
        'deviceToken': 'a' * 64,
        'driverId': 1,
        'driverName': 'Driver A',
      };
    }
    if (path.startsWith('/jobs')) {
      return {'deviceId': 'device-a', 'jobs': assigned, 'hasMore': false};
    }
    return {};
  }
}

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  testWidgets(
    'Driver activation is available only in Settings, never as a job connection screen',
    (tester) async {
      final api = AssignmentApi(), store = MemoryStore();
      final repo = DriverRepositoryImpl(api, store);
      final driver = DriverViewModel(repo, FakeDevice());
      await driver.initialize();
      await tester.pumpWidget(StrataApp(driver));
      await tester.pumpAndSettle();
      expect(find.text('Jobs'), findsWidgets);
      expect(find.byType(TextField), findsNothing);
      expect(find.text('Conectar trabajo'), findsNothing);
      await tester.tap(find.text('Settings').last);
      await tester.pumpAndSettle();
      await tester.tap(
        find.widgetWithText(OutlinedButton, 'Identificar conductor'),
      );
      await tester.pumpAndSettle();
      await tester.enterText(find.byType(TextField).last, 'b' * 64);
      await tester.tap(find.widgetWithText(FilledButton, 'Activar conductor'));
      await tester.pumpAndSettle();
      expect(driver.driver!['driverName'], 'Driver A');
      expect(driver.driverVerified, isTrue);
      expect(find.byType(AlertDialog), findsNothing);
      expect(find.text('Conectar trabajo'), findsNothing);
      await tester.pumpWidget(const SizedBox.shrink());
      driver.dispose();
      api.close();
    },
  );
  test('Configured Firebase must not suppress an assignment discovered while iOS is open', () async {
    final store = MemoryStore(),
        api = AssignmentApi(),
        service = FakeNotices(pushConfigured: true);
    final repo = DriverRepositoryImpl(api, store);
    await repo.pairDriver(
      'https://dispatch.example.com/dispatch-driver-connect/${'b' * 64}',
    );
    final notices = DriverNotifications(store, api, service);
    await notices.initialize();
    await notices.setEnabled(true);
    api.assigned.add({
      'id': 7,
      'token': '1234567890abcdef1234567890abcdef',
      'status': 'Sent',
      'eventId': 11,
    });
    await repo.synchronizeAssignments();
    final session = (await repo.sessions()).single;
    final job = AssignedJob.fromJson(session.id, {
      'job': {'id': 7, 'status': 'Sent'},
      'order': {'name': 'Tarea A'},
      'messages': <Json>[],
      'tickets': <Json>[],
    });
    await notices.observe([job]);
    expect(notices.items.length, 1);
    expect(service.shown.length, 1);
    notices.pullAssignments = repo.synchronizeAssignments;
    await notices.receivePush({
      'type': 'job_assigned',
      'deviceId': 'device-a',
      'jobId': '7',
      'eventId': 'assignment:11',
    });
    expect(notices.items.length, 1);
    expect(service.shown.length, 1);
    api.assigned.single['eventId'] = 12;
    await repo.synchronizeAssignments();
    await notices.observe([job]);
    expect(notices.items.length, 2);
    expect(service.shown.length, 2);
    notices.dispose();
    api.close();
  });
  testWidgets(
    'A paired driver receives a future assignment and accepts it from the app',
    (tester) async {
      final store = MemoryStore(), api = InteractiveAssignmentApi();
      final repo = DriverRepositoryImpl(api, store);
      await repo.pairDriver(
        'https://dispatch.example.com/dispatch-driver-connect/${'b' * 64}',
      );
      final notices = DriverNotifications(store, api, FakeNotices());
      final driver = DriverViewModel(
        repo,
        FakeDevice(),
        notifications: notices,
      );
      await driver.initialize();
      await tester.pumpWidget(StrataApp(driver));
      await tester.pumpAndSettle();
      expect(find.text('Jobs'), findsWidgets);
      expect(find.text('Enlace del trabajo'), findsNothing);
      api.assigned.add({
        'id': 7,
        'token': '1234567890abcdef1234567890abcdef',
        'status': 'Sent',
        'eventId': 11,
      });
      await driver.refresh();
      await tester.pumpAndSettle();
      expect(notices.items.single['title'], 'Nuevo trabajo asignado');
      expect(find.text('Pendiente'), findsOneWidget);
      expect(find.byTooltip('Conectar otro trabajo'), findsNothing);
      expect(find.text('Conectar trabajo'), findsNothing);
      await Scrollable.ensureVisible(
        tester.element(find.widgetWithText(FilledButton, 'Aceptar solicitud')),
        alignment: 0.5,
      );
      await tester.pumpAndSettle();
      await tester.tap(find.widgetWithText(FilledButton, 'Aceptar solicitud'));
      await tester.pumpAndSettle();
      await tester.tap(find.widgetWithText(FilledButton, 'Aceptar'));
      await tester.pumpAndSettle();
      expect(api.calls.where((c) => c['status'] == 'Accepted').length, 1);
      expect(driver.jobs.single.status, 'Accepted');
      expect(tester.takeException(), isNull);
      await tester.pumpWidget(const SizedBox.shrink());
      driver.dispose();
      api.close();
    },
  );
  test('An active app without Firebase notifies when polling discovers its new assignment', () async {
    final store = MemoryStore(), api = AssignmentApi();
    final repo = DriverRepositoryImpl(api, store);
    final service = FakeNotices();
    final notices = DriverNotifications(store, api, service);
    await notices.initialize();
    await notices.setEnabled(true);
    await repo.pairDriver(
      'https://dispatch.example.com/dispatch-driver-connect/${'b' * 64}',
    );
    api.assigned.add({
      'id': 7,
      'token': '1234567890abcdef1234567890abcdef',
      'status': 'Sent',
      'eventId': 11,
    });
    await repo.synchronizeAssignments();
    final session = (await repo.sessions()).single;
    final job = AssignedJob.fromJson(session.id, {
      'job': {'id': 7, 'status': 'Sent'},
      'order': {'name': 'Tarea A'},
      'messages': <Json>[],
      'tickets': <Json>[],
    });
    await notices.observe([job]);
    await notices.observe([job]);
    expect(notices.items.single['title'], 'Nuevo trabajo asignado');
    expect(service.shown.length, 1);
    notices.dispose();
    api.close();
  });
  test('An obsolete device binding can be removed after a server 401, but not after a connection failure', () async {
    final store = MemoryStore(), api = AssignmentApi();
    final repo = DriverRepositoryImpl(api, store);
    await repo.pairDriver(
      'https://dispatch.example.com/dispatch-driver-connect/${'b' * 64}',
    );
    api.revokeStatus = 500;
    await expectLater(repo.disconnectDriver(), throwsA(isA<AppFailure>()));
    expect(await repo.driverBinding(), isNotNull);
    api.revokeStatus = 401;
    await repo.disconnectDriver();
    expect(await repo.driverBinding(), isNull);
    api.close();
  });
  test('Pairing before assignment imports future jobs and opens only a matching driver push', () async {
    final store = MemoryStore(), api = AssignmentApi();
    final repo = DriverRepositoryImpl(api, store);
    final service = FakeNotices(pushConfigured: true);
    final notices = DriverNotifications(store, api, service);
    await notices.initialize();
    await repo.pairDriver(
      'https://dispatch.example.com/dispatch-driver-connect/${'b' * 64}',
    );
    expect(await repo.sessions(), isEmpty);
    expect((await repo.driverBinding())!['driverName'], 'Driver A');
    notices.pullAssignments = repo.synchronizeAssignments;
    var changed = 0;
    notices.onAssignmentsReceived = () {
      changed++;
    };
    api.assigned.add({'id': 7, 'token': '1234567890abcdef1234567890abcdef'});
    await notices.receivePush({
      'type': 'job_assigned',
      'deviceId': 'device-b',
      'jobId': '7',
      'eventId': 'assignment:1',
    });
    expect(notices.items, isEmpty);
    expect(await repo.sessions(), isEmpty);
    await notices.receivePush({
      'type': 'job_assigned',
      'deviceId': 'device-a',
      'jobId': '7',
      'eventId': 'assignment:1',
      'opened': true,
    });
    final session = (await repo.sessions()).single;
    expect(notices.items.single['sessionId'], session.id);
    expect(notices.tappedSession, session.id);
    expect(changed, 1);
    expect(service.shown, isEmpty);
    await notices.receivePush({
      'type': 'job_assigned',
      'deviceId': 'device-a',
      'jobId': '7',
      'eventId': 'assignment:1',
    });
    expect(notices.items.length, 1);
    expect((await repo.sessions()).length, 1);
    expect(
      api.driverCalls
          .where((c) => c['path'].toString().startsWith('/jobs'))
          .every((c) => c['credential'] == 'a' * 64),
      isTrue,
    );
    await repo.disconnectDriver();
    expect(await repo.driverBinding(), isNull);
    expect(await repo.sessions(), isEmpty);
    notices.dispose();
    api.close();
  });
  test('Assignment synchronization updates status, withdraws and restores jobs without deleting queued data', () async {
    final api = InteractiveAssignmentApi(), store = MemoryStore();
    final repo = DriverRepositoryImpl(api, store);
    await repo.pairDriver(
      'https://dispatch.example.com/dispatch-driver-connect/${'b' * 12}',
    );
    api.assigned.add({
      'id': 7,
      'token': '1234567890abcdef1234567890abcdef',
      'status': 'Sent',
    });
    await repo.synchronizeAssignments();
    final session = (await repo.sessions()).single;
    expect((await repo.load(session)).status, 'Sent');
    api.status = 'Accepted';
    api.assigned.single['status'] = 'Accepted';
    await repo.synchronizeAssignments();
    expect((await repo.load(session)).status, 'Accepted');
    api.status = 'Cancelled';
    api.assigned.single['status'] = 'Cancelled';
    await repo.synchronizeAssignments();
    final cancelled = await repo.load(session);
    expect(cancelled.status, 'Cancelled');
    expect(cancelled.canCapture, isFalse);
    await store.write('outbox', 'pending-test', {'fixture': 'retained'});
    await store.write('photo', 'pending-test', {'fixture': 'retained'});
    api.assigned.clear();
    await repo.synchronizeAssignments();
    await expectLater(
      repo.load(session),
      throwsA(isA<AppFailure>().having((e) => e.statusCode, 'withdrawn', 410)),
    );
    expect(await store.read('outbox', 'pending-test'), isNotNull);
    expect(await store.read('photo', 'pending-test'), isNotNull);
    api.assigned.add({'id': 7, 'token': session.link.token, 'status': 'Sent'});
    api.status = 'Sent';
    await repo.synchronizeAssignments();
    expect((await repo.load(session)).status, 'Sent');
    api.close();
  });
  test('Invalid pairing links never reach the API', () async {
    final api = AssignmentApi();
    final repo = DriverRepositoryImpl(api, MemoryStore());
    for (final link in [
      'http://dispatch.example.com/dispatch-driver-connect/${'b' * 64}',
      'https://dispatch.example.com/dispatch-driver-connect/bad',
      'https://user:secret@dispatch.example.com/dispatch-driver-connect/${'b' * 64}',
    ]) {
      await expectLater(repo.pairDriver(link), throwsA(anything));
    }
    expect(api.driverCalls, isEmpty);
    api.close();
  });
}
