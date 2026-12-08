import 'package:flutter_test/flutter_test.dart';
import 'package:integration_test/integration_test.dart';
import 'package:flutter_local_notifications/flutter_local_notifications.dart';
import 'package:material_ui/material_ui.dart';
import 'package:strata_driver/data/notification_service.dart';

void main() {
  IntegrationTestWidgetsFlutterBinding.ensureInitialized();
  testWidgets(
    'Android permission, notification channel, display and cancellation',
    (tester) async {
      await tester.pumpWidget(
        const MaterialApp(
          home: Scaffold(body: Text('STRATA notification test')),
        ),
      );
      final service = NativeNotificationService();
      await service.initialize(
        onTap: (_) {},
        onPush: (_) {},
        onTokenChanged: () {},
      );
      expect(await service.requestPermission(), isTrue);
      await service.show(4121, 'fixture-session');
      final active = await FlutterLocalNotificationsPlugin()
          .getActiveNotifications();
      expect(
        active.any((n) => n.id == 4121 && n.title == 'STRATA Driver'),
        isTrue,
      );
      expect(
        active.singleWhere((n) => n.id == 4121).body,
        isNot(contains('fixture-session')),
      );
      await service.cancelAll();
      expect(
        await FlutterLocalNotificationsPlugin().getActiveNotifications(),
        isEmpty,
      );
      service.dispose();
    },
  );
}
