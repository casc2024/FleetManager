import 'package:flutter_test/flutter_test.dart';
import 'package:strata_driver/data/notification_service.dart';
import 'package:strata_driver/features/notifications/driver_notifications.dart';
import 'package:strata_driver/domain/models.dart';

import 'repository_test.dart' show MemoryStore, FakeApi;

class FakeNotices implements NotificationService {
  FakeNotices({this.pushConfigured = false});
  @override
  final bool pushConfigured;
  bool permitted = true, disabled = false;
  final shown = <String>[];
  @override
  Future<void> initialize({
    required void Function(String) onTap,
    required void Function(Map<String, dynamic>) onPush,
    required void Function() onTokenChanged,
  }) async {}
  @override
  Future<bool> requestPermission() async => permitted;
  @override
  Future<String?> token() async => 'fixture_registration_identifier';
  @override
  Future<void> disablePush() async {
    disabled = true;
  }

  @override
  Future<void> show(int id, String payload) async {
    shown.add(payload);
  }

  @override
  Future<void> cancelAll() async {
    shown.clear();
  }

  @override
  void dispose() {}
}

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  late MemoryStore store;
  late FakeApi api;
  late FakeNotices service;
  late DriverNotifications notices;
  const sessionId =
      'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa';
  AssignedJob job({
    String status = 'Accepted',
    List<Json> messages = const [],
    List<Json> tickets = const [],
    bool cached = false,
  }) => AssignedJob.fromJson(sessionId, {
    'job': {'id': 7, 'status': status},
    'order': {'name': 'Test job', 'revision': 1},
    'messages': messages,
    'tickets': tickets,
  }, cached: cached);
  setUp(() async {
    store = MemoryStore();
    api = FakeApi();
    service = FakeNotices();
    store.links = [
      DriverSession(
        id: sessionId,
        label: 'Test job',
        link: JobLink.parse(
          'https://dispatch.example.com/dispatch-driver/1234567890abcdef1234567890abcdef',
        ),
      ),
    ];
    notices = DriverNotifications(store, api, service);
    await notices.initialize();
  });
  tearDown(() {
    notices.dispose();
    api.close();
  });
  test('Initial history is a baseline; new dispatcher messages notify exactly once', () async {
    await notices.setEnabled(true);
    await notices.observe([
      job(
        messages: [
          {'id_message': 1, 'body': 'Old', 'sender': 'Dispatch'},
        ],
      ),
    ]);
    expect(notices.items, isEmpty);
    final updated = job(
      messages: [
        {'id_message': 1, 'body': 'Old', 'sender': 'Dispatch'},
        {'id_message': 2, 'body': 'New pickup time', 'sender': 'Dispatch'},
        {'id_message': 3, 'body': 'My reply', 'sender': 'driver:Alex'},
      ],
    );
    await notices.observe([updated]);
    await notices.observe([updated]);
    expect(notices.unread, 1);
    expect(service.shown.length, 1);
    expect(notices.items.single['body'], 'New pickup time');
    await notices.readAll();
    expect(notices.unread, 0);
  });
  test(
    'Cached responses cannot generate changes or overwrite the baseline',
    () async {
      await notices.observe([job()]);
      await notices.observe([job(status: 'Cancelled', cached: true)]);
      expect(notices.items, isEmpty);
      await notices.observe([job(status: 'Cancelled')]);
      expect(notices.items.length, 1);
    },
  );
  test('Denied permission keeps alerts off; inbox survives restarts and disconnect removes it', () async {
    service.permitted = false;
    await notices.setEnabled(true);
    expect(notices.enabled, isFalse);
    expect(notices.error, contains('Permiso'));
    await notices.observe([job()]);
    await notices.observe([
      job(
        tickets: [
          {
            'id': 12,
            'ticketNumber': 'BOL-12',
            'status': 'Rejected',
            'revision': 2,
          },
        ],
      ),
    ]);
    expect(notices.unread, 1);
    expect(service.shown, isEmpty);
    final restarted = DriverNotifications(store, api, FakeNotices());
    await restarted.initialize();
    expect(restarted.unread, 1);
    await restarted.forget(sessionId);
    expect(restarted.items, isEmpty);
    restarted.dispose();
  });
  test('Push is isolated to connected jobs, deduplicated and does not redisplay a tapped notification', () async {
    await notices.setEnabled(true);
    await notices.receivePush({'eventId': 'push:1:2', 'sessionId': 'unknown'});
    expect(notices.items, isEmpty);
    await Future.wait([
      notices.receivePush({
        'eventId': 'push:1:2',
        'sessionId': sessionId,
        'opened': true,
      }),
      notices.receivePush({'eventId': 'push:1:2', 'sessionId': sessionId}),
    ]);
    expect(notices.items.length, 1);
    expect(service.shown, isEmpty);
  });
  test('Push registration is opt-in, stable per installation, and disabled on request', () async {
    final push = FakeNotices(pushConfigured: true);
    final center = DriverNotifications(store, api, push);
    await store.write('driver_binding', 'current', {
      'origin': 'https://dispatch.example.com',
      'deviceToken': 'fixture-secret',
      'deviceId': 'device-one',
      'driverId': 1,
    });
    await center.initialize();
    expect(api.calls, isEmpty);
    await center.setEnabled(true);
    await center.register();
    expect(api.calls.length, 2);
    expect(
      api.calls[0]['registrationToken'],
      api.calls[1]['registrationToken'],
    );
    expect(api.driverCalls.first['path'], '/push');
    expect(api.driverCalls.first['credential'], 'fixture-secret');
    await center.setEnabled(false);
    expect(push.disabled, isTrue);
    expect(api.driverCalls.any((c) => c['path'] == '/push/disable'), isTrue);
    center.dispose();
  });
}
