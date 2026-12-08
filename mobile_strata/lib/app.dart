import 'package:material_ui/material_ui.dart';

import 'features/jobs/driver_view_model.dart';
import 'presentation/connect_screen.dart';
import 'presentation/home_shell.dart';
import 'presentation/theme.dart';

class StrataApp extends StatelessWidget {
  const StrataApp(this.model, {super.key});
  final DriverViewModel model;
  @override
  Widget build(BuildContext context) => AnimatedBuilder(
    animation: model,
    builder: (context, _) => MaterialApp(
      title: 'STRATA Driver',
      debugShowCheckedModeBanner: false,
      theme: StrataTheme.light,
      home: !model.initialized
          ? const Scaffold(body: Center(child: CircularProgressIndicator()))
          : model.sessions.isEmpty && model.driver == null
          ? ConnectScreen(model)
          : HomeShell(model),
    ),
  );
}
