import 'dart:async';

import 'package:material_ui/material_ui.dart';

import 'app.dart';
import 'data/device_services.dart';
import 'data/driver_api.dart';
import 'data/driver_repository_impl.dart';
import 'data/encrypted_store.dart';
import 'data/notification_service.dart';
import 'features/notifications/driver_notifications.dart';
import 'features/jobs/driver_view_model.dart';

void main() {
  WidgetsFlutterBinding.ensureInitialized();
  final api = DriverApi();
  final store = EncryptedStore();
  final repository = DriverRepositoryImpl(api, store);
  final model = DriverViewModel(
    repository,
    NativeDeviceServices(),
    notifications: DriverNotifications(store, api, NativeNotificationService()),
  );
  runApp(StrataApp(model));
  unawaited(model.initialize());
}
