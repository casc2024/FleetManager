import 'package:flutter/foundation.dart';
import 'package:flutter/services.dart';
import 'package:flutter_local_notifications/flutter_local_notifications.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:strata_driver/data/notification_service.dart';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  test('APNs registration waits for Apple before registering push', () async {
    var reads = 0, waits = 0;
    final ready = await waitForApplePushRegistration(
      () async => ++reads < 3 ? null : 'apns-fixture',
      pause: (_) async {
        waits++;
      },
    );
    expect(ready, isTrue);
    expect(reads, 3);
    expect(waits, 2);
  });
  test('APNs waiting is bounded when signing or connectivity prevents registration', () async {
    var reads = 0;
    expect(
      await waitForApplePushRegistration(
        () async {
          reads++;
          return null;
        },
        attempts: 3,
        pause: (_) async {},
      ),
      isFalse,
    );
    expect(reads, 3);
  });
  group('iOS notification bridge', () {
    const channel = MethodChannel('dexterous.com/flutter/local_notifications');
    final calls = <MethodCall>[];
    var granted = true;
    setUp(() {
      calls.clear();
      granted = true;
      debugDefaultTargetPlatformOverride = TargetPlatform.iOS;
      IOSFlutterLocalNotificationsPlugin.registerWith();
      TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
          .setMockMethodCallHandler(channel, (call) async {
            calls.add(call);
            return switch (call.method) {
              'initialize' => true,
              'getNotificationAppLaunchDetails' => {
                'notificationLaunchedApp': false,
              },
              'requestPermissions' => granted,
              _ => null,
            };
          });
    });
    tearDown(() {
      TestDefaultBinaryMessengerBinding.instance.defaultBinaryMessenger
          .setMockMethodCallHandler(channel, null);
      debugDefaultTargetPlatformOverride = null;
      AndroidFlutterLocalNotificationsPlugin.registerWith();
    });
    test('Starts without a permission prompt, then explicitly requests iOS permission', () async {
      final service = NativeNotificationService();
      await service.initialize(
        onTap: (_) {},
        onPush: (_) {},
        onTokenChanged: () {},
      );
      expect(calls.where((c) => c.method == 'requestPermissions'), isEmpty);
      expect(await service.requestPermission(), isTrue);
      granted = false;
      expect(await service.requestPermission(), isFalse);
      service.dispose();
    });
    test('iOS shows a generic notification with sound and an internal navigation payload', () async {
      final service = NativeNotificationService();
      await service.initialize(
        onTap: (_) {},
        onPush: (_) {},
        onTokenChanged: () {},
      );
      await service.show(17, 'fixture-session');
      final args =
          calls.singleWhere((c) => c.method == 'show').arguments as Map;
      expect(args['payload'], 'fixture-session');
      expect(args['body'], isNot(contains('fixture-session')));
      expect((args['platformSpecifics'] as Map)['presentSound'], isTrue);
      expect(
        calls.where((c) => c.method == 'createNotificationChannel'),
        isEmpty,
      );
      await service.cancelAll();
      expect(calls.last.method, 'cancelAll');
      service.dispose();
    });
  });
}
