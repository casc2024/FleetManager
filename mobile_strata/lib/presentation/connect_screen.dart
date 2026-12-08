import 'package:material_ui/material_ui.dart';

import '../features/jobs/driver_view_model.dart';
import 'theme.dart';
import 'widgets.dart';

class ConnectScreen extends StatefulWidget {
  const ConnectScreen(this.model, {super.key, this.canClose = false});
  final DriverViewModel model;
  final bool canClose;
  @override
  State<ConnectScreen> createState() => _ConnectScreenState();
}

class _ConnectScreenState extends State<ConnectScreen> {
  final _link = TextEditingController();
  @override
  void dispose() {
    _link.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) => AnimatedBuilder(
    animation: widget.model,
    builder: (context, _) => Scaffold(
      appBar: widget.canClose
          ? AppBar(title: const Text('Conectar trabajo'))
          : null,
      body: SafeArea(
        child: Center(
          child: SingleChildScrollView(
            padding: const EdgeInsets.all(24),
            child: ConstrainedBox(
              constraints: const BoxConstraints(maxWidth: 460),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.stretch,
                children: [
                  Image.asset(
                    'assets/strata-logo.png',
                    height: 78,
                    fit: BoxFit.contain,
                  ),
                  const SizedBox(height: 24),
                  const Text(
                    'STRATA Driver',
                    textAlign: TextAlign.center,
                    style: TextStyle(
                      fontSize: 30,
                      fontWeight: FontWeight.bold,
                      color: StrataTheme.navy,
                    ),
                  ),
                  const SizedBox(height: 12),
                  const Text(
                    'Tus trabajos y tickets, conectados con despacho.',
                    textAlign: TextAlign.center,
                    style: TextStyle(fontSize: 16, color: StrataTheme.gray),
                  ),
                  const SizedBox(height: 32),
                  ErrorNotice(widget.model.error),
                  TextField(
                    controller: _link,
                    keyboardType: TextInputType.url,
                    autocorrect: false,
                    enableSuggestions: false,
                    maxLines: 3,
                    enabled: !widget.model.busy,
                    decoration: const InputDecoration(
                      labelText:
                          'Enlace de vinculación del conductor o del trabajo',
                      hintText: 'https://tu-servidor/dispatch-driver/...',
                      prefixIcon: Icon(Icons.link),
                    ),
                  ),
                  const SizedBox(height: 14),
                  const Text(
                    'Para recibir nuevas asignaciones automáticamente, pega el enlace de vinculación de tu conductor generado en Dispatch. Los enlaces individuales abren un solo trabajo.',
                    style: TextStyle(fontSize: 13, color: StrataTheme.gray),
                  ),
                  const SizedBox(height: 24),
                  FilledButton.icon(
                    onPressed: widget.model.busy
                        ? null
                        : () async {
                            final success = await widget.model.connect(
                              _link.text,
                            );
                            if (success && context.mounted && widget.canClose) {
                              Navigator.pop(context);
                            }
                          },
                    icon: widget.model.busy
                        ? const SizedBox(
                            width: 18,
                            height: 18,
                            child: CircularProgressIndicator(strokeWidth: 2),
                          )
                        : const Icon(Icons.arrow_forward),
                    label: Text(
                      widget.model.busy ? 'Conectando…' : 'Conectar trabajo',
                    ),
                  ),
                  const SizedBox(height: 24),
                  const Text(
                    'Conexión segura • Datos pendientes cifrados',
                    textAlign: TextAlign.center,
                    style: TextStyle(fontSize: 12, color: StrataTheme.gray),
                  ),
                ],
              ),
            ),
          ),
        ),
      ),
    ),
  );
}
