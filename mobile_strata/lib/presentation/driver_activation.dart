import 'package:material_ui/material_ui.dart';

import '../features/jobs/driver_view_model.dart';

Future<void> showDriverActivation(
  BuildContext context,
  DriverViewModel model,
) => showDialog<void>(
  context: context,
  barrierDismissible: false,
  builder: (_) => _DriverActivation(model),
);

class _DriverActivation extends StatefulWidget {
  const _DriverActivation(this.model);
  final DriverViewModel model;
  @override
  State<_DriverActivation> createState() => _DriverActivationState();
}

class _DriverActivationState extends State<_DriverActivation> {
  final server = TextEditingController(
    text: const String.fromEnvironment(
      'DISPATCH_BASE_URL',
      defaultValue: 'https://fleetmanager-production-fed4.up.railway.app',
    ),
  );
  final code = TextEditingController();
  bool saving = false;
  String? error;
  @override
  void dispose() {
    server.dispose();
    code.dispose();
    super.dispose();
  }

  Future<void> _submitActivation() async {
    final value = code.text.trim();
    final link = RegExp(r'^[a-f0-9]{64}$').hasMatch(value)
        ? '${server.text.trim().replaceFirst(RegExp(r'/+$'), '')}/dispatch-driver-connect/$value'
        : value;
    setState(() {
      saving = true;
      error = null;
    });
    final ok = await widget.model.pairDriver(link);
    if (!mounted) return;
    if (ok) {
      Navigator.pop(context);
    } else {
      setState(() {
        saving = false;
        error = widget.model.error ?? 'No se pudo identificar el conductor.';
      });
    }
  }

  @override
  Widget build(BuildContext context) => PopScope(
    canPop: !saving,
    child: AlertDialog(
      title: const Text('Identificar conductor'),
      content: SingleChildScrollView(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            const Text(
              'Se realiza una sola vez. Después, las solicitudes aparecen automáticamente en Jobs. Solicita a Dispatch el código de activación de tu conductor.',
            ),
            const SizedBox(height: 16),
            TextField(
              controller: server,
              enabled: !saving,
              keyboardType: TextInputType.url,
              decoration: const InputDecoration(labelText: 'Servidor Dispatch'),
            ),
            const SizedBox(height: 12),
            TextField(
              controller: code,
              enabled: !saving,
              autocorrect: false,
              enableSuggestions: false,
              maxLines: 3,
              decoration: const InputDecoration(
                labelText: 'Código de activación del conductor',
                hintText: 'Código de un solo uso o enlace de activación',
              ),
            ),
            if (error != null)
              Padding(
                padding: const EdgeInsets.only(top: 12),
                child: Text(error!, style: const TextStyle(color: Colors.red)),
              ),
            if (saving)
              const Padding(
                padding: EdgeInsets.all(12),
                child: LinearProgressIndicator(),
              ),
          ],
        ),
      ),
      actions: [
        TextButton(
          onPressed: saving ? null : () => Navigator.pop(context),
          child: const Text('Cancelar'),
        ),
        FilledButton(
            onPressed: saving ? null : _submitActivation,
          child: const Text('Activar conductor'),
        ),
      ],
    ),
  );
}
