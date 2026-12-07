import 'dart:async';

import 'package:material_ui/material_ui.dart';

import 'app.dart';
import 'data/device_services.dart';
import 'data/driver_api.dart';
import 'data/driver_repository_impl.dart';
import 'data/encrypted_store.dart';
import 'features/jobs/driver_view_model.dart';

void main() {
  WidgetsFlutterBinding.ensureInitialized();
  final repository = DriverRepositoryImpl(DriverApi(), EncryptedStore());
  final model = DriverViewModel(repository, NativeDeviceServices());
  runApp(StrataApp(model));
  unawaited(model.initialize());
}
