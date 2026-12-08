import 'package:flutter/foundation.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:integration_test/integration_test.dart';
import 'package:flutter_local_notifications/flutter_local_notifications.dart';
import 'package:material_ui/material_ui.dart';
import 'package:strata_driver/data/notification_service.dart';

void main() {
  IntegrationTestWidgetsFlutterBinding.ensureInitialized();
  testWidgets('iPhone permission, visible notification and cancellation', (
    tester,
  ) async {
    expect(defaultTargetPlatform, TargetPlatform.iOS);
    await tester.pumpWidget(
      const MaterialApp(
        home: Scaffold(body: Text('STRATA iOS notification test')),
      ),
    );
    final service = NativeNotificationService();
    await service.initialize(
      onTap: (_) {},
      onPush: (_) {},
      onTokenChanged: () {},
    );
    // On the first run, grant permission in the iPhone's system dialog.
    expect(await service.requestPermission(), isTrue);
    await service.show(4122, 'fixture-ios-session');
    await tester.pump(const Duration(seconds: 1));
    final notices = await FlutterLocalNotificationsPlugin()
        .getActiveNotifications();
    expect(
      notices.any((n) => n.id == 4122 && n.title == 'STRATA Driver'),
      isTrue,
    );
    await service.cancelAll();
    expect(
      await FlutterLocalNotificationsPlugin().getActiveNotifications(),
      isEmpty,
    );
    service.dispose();
  });
}
