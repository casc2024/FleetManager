import 'package:material_ui/material_ui.dart';

import '../features/jobs/driver_view_model.dart';
import '../data/driver_api.dart';
import '../domain/models.dart';
import '../core/app_config.dart';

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
  final phone = TextEditingController();
  final api = DriverApi();
  bool phoneMode = false;
  String? challenge;
  bool saving = false;
  String? error;
  @override
  void dispose() {
    server.dispose();
    code.dispose();
    phone.dispose();
    api.close();
    super.dispose();
  }

  Future<void> _submitActivation() async {
    if (phoneMode) {
      if (challenge == null ||
          !RegExp(r'^[0-9]{6}$').hasMatch(code.text.trim())) {
        setState(() => error = 'Request and enter the six-digit SMS code.');
        return;
      }
      setState(() {
        saving = true;
        error = null;
      });
      try {
        final result = await api.driverCall(
          _origin(),
          path: '/otp/verify',
          body: {'challenge': challenge, 'code': code.text.trim()},
        );
        final ok = await widget.model.pairDriver(
          '${_origin()}/dispatch-driver-connect/${text(result, 'pairingToken')}',
        );
        if (!mounted) return;
        if (ok) {
          Navigator.pop(context);
          return;
        }
        setState(() => error = widget.model.error ?? 'Driver sign-in failed.');
      } catch (e) {
        if (mounted) {
          setState(
            () => error = e is AppFailure
                ? e.message
                : 'Unable to verify the code.',
          );
        }
      } finally {
        if (mounted) setState(() => saving = false);
      }
      return;
    }
    final value = code.text.trim();
    final activation = value.toUpperCase().replaceAll(RegExp(r'[^0-9A-Z]'), '');
    final link = RegExp(r'^[0-9A-Z]{12}$').hasMatch(activation)
        ? '${server.text.trim().replaceFirst(RegExp(r'/+$'), '')}/dispatch-driver-connect/$activation'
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
        error = widget.model.error ?? 'The driver could not be identified.';
      });
    }
  }

  Uri _origin() {
    final uri = Uri.tryParse(server.text.trim());
    if (uri == null ||
        uri.scheme != 'https' ||
        uri.host.isEmpty ||
        uri.userInfo.isNotEmpty ||
        uri.hasQuery ||
        uri.hasFragment ||
        !['', '/'].contains(uri.path)) {
      throw const AppFailure('Enter the HTTPS Dispatch server address.');
    }
    return uri.replace(path: '');
  }

  Future<void> _requestCode() async {
    setState(() {
      saving = true;
      error = null;
    });
    try {
      final result = await api.driverCall(
        _origin(),
        path: '/otp/request',
        body: {'phone': phone.text.trim()},
      );
      if (!mounted) return;
      setState(() {
        challenge = text(result, 'challenge');
        code.clear();
        error = 'If your phone is registered, the code will arrive by SMS. It expires in five minutes.';
      });
    } catch (e) {
      if (mounted) {
        setState(
          () => error = e is AppFailure
              ? e.message
              : 'Unable to request an SMS code.',
        );
      }
    } finally {
      if (mounted) setState(() => saving = false);
    }
  }

  @override
  Widget build(BuildContext context) => PopScope(
    canPop: !saving,
    child: AlertDialog(
      title: const Text('Identify driver'),
      content: SingleChildScrollView(
        child: Column(
          mainAxisSize: MainAxisSize.min,
          children: [
            const Text(
              'Done once. After that, requests appear automatically in Jobs. Ask Dispatch for your driver activation code.',
            ),
            const SizedBox(height: 16),
            TextField(
              controller: server,
              enabled: !saving,
              keyboardType: TextInputType.url,
              decoration: const InputDecoration(labelText: 'Dispatch server'),
            ),
            const SizedBox(height: 12),
            TextButton(
              onPressed: saving
                  ? null
                  : () => setState(() {
                      phoneMode = !phoneMode;
                      challenge = null;
                      code.clear();
                      error = null;
                    }),
              child: Text(
                phoneMode
                    ? 'Use a Dispatch activation link'
                    : 'Sign in with phone and SMS code',
              ),
            ),
            if (phoneMode) ...[
              TextField(
                controller: phone,
                enabled: !saving,
                keyboardType: TextInputType.phone,
                decoration: const InputDecoration(
                  labelText: 'Driver phone (+1...)',
                ),
              ),
              TextButton(
                onPressed: saving ? null : _requestCode,
                child: const Text('Request SMS code'),
              ),
            ],
            TextField(
              controller: code,
              enabled: !saving,
              autocorrect: false,
              enableSuggestions: false,
              maxLines: phoneMode ? 1 : 3,
              keyboardType: phoneMode
                  ? TextInputType.number
                  : TextInputType.text,
              decoration: InputDecoration(
                labelText: phoneMode
                    ? 'SMS code'
                    : 'Driver activation code',
                hintText: phoneMode
                    ? 'Six-digit code'
                    : 'One-time code or activation link',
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
          child: const Text('Cancel'),
        ),
        FilledButton(
          onPressed: saving ? null : _submitActivation,
          child: const Text('Activate driver'),
        ),
      ],
    ),
  );
}
