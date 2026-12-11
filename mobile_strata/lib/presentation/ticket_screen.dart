import 'package:material_ui/material_ui.dart';
import 'package:flutter/services.dart';
import 'package:intl/intl.dart';

import '../domain/models.dart';
import '../features/tickets/ticket_view_model.dart';
import 'theme.dart';
import 'widgets.dart';

class TicketScreen extends StatefulWidget {
  const TicketScreen(this.model, {super.key, this.recovered});
  final TicketViewModel model;
  final PickedTicketPhoto? recovered;
  @override
  State<TicketScreen> createState() => _TicketScreenState();
}

class _TicketScreenState extends State<TicketScreen> {
  final _number = TextEditingController(),
      _tons = TextEditingController(),
      _gross = TextEditingController(),
      _tare = TextEditingController(),
      _date = TextEditingController(),
      _time = TextEditingController();
  bool _leaving = false;
  TicketViewModel get model => widget.model;
  @override
  void initState() {
    super.initState();
    if (widget.recovered != null) {
      model.useRecovered(widget.recovered!);
      _suggest();
    } else {
      WidgetsBinding.instance.addPostFrameCallback((_) => _recover());
    }
  }

  Future<void> _recover() async {
    try {
      final recovered = await model.device.recoverLostImage();
      if (recovered == null || !mounted || model.photo != null) return;
      if (await confirmAction(
            context,
            'Photo recovered from camera',
            'Does this photo belong to job ${model.job.title}? Check the image and details before sending.',
            action: 'Use photo',
          ) &&
          mounted) {
        model.useRecovered(recovered);
        _suggest();
      }
    } catch (_) {
      /* Manual capture remains available if camera recovery fails. */
    }
  }

  @override
  void dispose() {
    for (final c in [_number, _tons, _gross, _tare, _date, _time]) {
      c.dispose();
    }
    model.dispose();
    super.dispose();
  }

  void _suggest() {
    final s = model.suggestions;
    if (s == null) return;
    _number.text = s.number ?? '';
    _tons.text = s.tons?.toStringAsFixed(3) ?? '';
    _gross.text = s.grossLb?.toString() ?? '';
    _tare.text = s.tareLb?.toString() ?? '';
    _date.text = s.date == null
        ? ''
        : DateFormat('MM/dd/yyyy').format(DateTime.parse(s.date!));
    _time.text = s.time ?? '';
  }

  Future<void> _pick(bool camera) async {
    if (model.photo != null &&
        !await confirmAction(
          context,
          'Replace the image?',
          'Ticket details will be suggested again from the new image. Review any manual corrections before replacing it.',
          action: 'Reemplazar',
        )) {
      return;
    }
    final previous = model.photo;
    await model.pick(camera: camera);
    if (!mounted) return;
    if (model.photo != null && model.photo != previous) _suggest();
  }

  bool get _calculated =>
      double.tryParse(_gross.text) != null &&
      double.tryParse(_tare.text) != null &&
      double.parse(_gross.text) > double.parse(_tare.text);
  void _weights() {
    model.changed();
    if (_calculated) {
      _tons.text =
          ((double.parse(_gross.text) - double.parse(_tare.text)) / 2000)
              .toStringAsFixed(3);
    }
    setState(() {});
  }

  Future<void> _back() async {
    if (model.saving || model.busy) return;
    if (model.photo == null ||
        await confirmAction(
          context,
          'Leave ticket?',
          'Not saved yet. The original image on the phone will not be deleted.',
          action: 'Salir',
        )) {
      if (mounted) {
        _leaving = true;
        Navigator.pop(context);
      }
    }
  }

  Future<void> _save() async {
    String? date;
    if (_date.text.isNotEmpty) {
      date = DateFormat('yyyy-MM-dd')
          .format(DateFormat('MM/dd/yyyy').parseStrict(_date.text));
    }
    final success = await model.save(
      ticketNumber: _number.text,
      tons: _tons.text,
      gross: _gross.text,
      tare: _tare.text,
      date: date,
      time: _time.text,
    );
    if (success && mounted) {
      _leaving = true;
      Navigator.pop(context, true);
    }
  }

  Widget _field(
    String label,
    TextEditingController controller, {
    bool numeric = false,
    bool readOnly = false,
    VoidCallback? onTap,
    String? suffix,
    double? size,
  }) => Padding(
    padding: const EdgeInsets.only(bottom: 18),
    child: TextField(
      enabled: !model.busy && !model.saving,
      controller: controller,
      readOnly: readOnly,
      onTap: onTap,
      onChanged: (_) => setState(() => model.changed()),
      maxLength: label.startsWith('Ticket Number')
          ? 40
          : label == 'Material'
          ? 120
          : null,
      keyboardType: numeric
          ? const TextInputType.numberWithOptions(decimal: true)
          : TextInputType.text,
      inputFormatters: numeric
          ? [FilteringTextInputFormatter.allow(RegExp(r'[0-9.]'))]
          : null,
      style: size == null
          ? null
          : TextStyle(fontSize: size, fontWeight: FontWeight.w600),
      decoration: InputDecoration(labelText: label, suffixText: suffix),
    ),
  );
  @override
  Widget build(BuildContext context) => AnimatedBuilder(
    animation: model,
    builder: (context, _) => PopScope(
      canPop: _leaving || model.photo == null && !model.saving && !model.busy,
      onPopInvokedWithResult: (didPop, _) {
        if (!didPop) _back();
      },
      child: Scaffold(
        appBar: AppBar(
          title: const Text('TERVOX Driver'),
          leading: BackButton(onPressed: _back),
        ),
        body: SafeArea(
          child: ListView(
            padding: const EdgeInsets.all(20),
            children: [
              const Text(
                'New Ticket',
                style: TextStyle(fontSize: 30, fontWeight: FontWeight.w600),
              ),
              const SizedBox(height: 6),
              Text(
                '${text(model.job.job, 'truck', 'Truck pending')} · ${text(model.job.order, 'material')}',
                style: const TextStyle(color: StrataTheme.gray),
              ),
              const SizedBox(height: 18),
              ErrorNotice(model.error),
              Container(
                height: model.photo == null ? null : 240,
                constraints: const BoxConstraints(minHeight: 155),
                padding: const EdgeInsets.all(12),
                decoration: BoxDecoration(
                  color: Colors.white,
                  borderRadius: BorderRadius.circular(3),
                  border: Border.all(color: const Color(0xFFC9DCEC)),
                ),
                child: model.photo == null
                    ? const Column(
                        mainAxisSize: MainAxisSize.min,
                        mainAxisAlignment: MainAxisAlignment.center,
                        children: [
                          Icon(
                            Icons.photo_camera_outlined,
                            size: 34,
                            color: StrataTheme.navy,
                          ),
                          SizedBox(height: 12),
                          Text(
                            'Capture your ticket',
                            style: TextStyle(fontWeight: FontWeight.w600),
                          ),
                          SizedBox(height: 8),
                          Text(
                            'Make sure the full ticket is visible.',
                            textAlign: TextAlign.center,
                            style: TextStyle(color: StrataTheme.gray),
                          ),
                        ],
                      )
                    : GestureDetector(
                        onTap: () => showDialog<void>(
                          context: context,
                          builder: (_) => Dialog.fullscreen(
                            child: Scaffold(
                              appBar: AppBar(
                                title: const Text('Imagen original'),
                              ),
                              body: InteractiveViewer(
                                minScale: .5,
                                maxScale: 6,
                                child: Center(
                                  child: Image.memory(model.photo!.bytes),
                                ),
                              ),
                            ),
                          ),
                        ),
                        child: Image.memory(
                          model.photo!.bytes,
                          fit: BoxFit.contain,
                        ),
                      ),
              ),
              const SizedBox(height: 12),
              FilledButton.icon(
                onPressed: model.busy || model.saving
                    ? null
                    : () => _pick(true),
                icon: const Icon(Icons.camera_alt_outlined),
                label: const Text('Take Photo / Retake'),
              ),
              const SizedBox(height: 10),
              OutlinedButton.icon(
                onPressed: model.busy || model.saving
                    ? null
                    : () => _pick(false),
                icon: const Icon(Icons.photo_library_outlined),
                label: const Text('Choose from Gallery'),
              ),
              if (model.busy)
                const Padding(
                  padding: EdgeInsets.symmetric(vertical: 16),
                  child: Column(
                    children: [
                      LinearProgressIndicator(),
                      SizedBox(height: 8),
                      Text('Processing on device…'),
                    ],
                  ),
                ),
              if (model.notice != null)
                Padding(
                  padding: const EdgeInsets.symmetric(vertical: 12),
                  child: Text(
                    model.notice!,
                    style: const TextStyle(color: StrataTheme.navy),
                  ),
                ),
              if (model.photo != null)
                Padding(
                  padding: const EdgeInsets.symmetric(vertical: 12),
                  child: Text(
                    model.busy
                        ? 'Photo loaded. Reading ticket details…'
                        : model.photo!.ocrError ??
                              (model.photo!.ocrText.isEmpty
                                  ? 'Text could not be extracted. Enter the details manually.'
                                  : 'OCR complete. Compare the details with the photo before sending.'),
                    style: const TextStyle(
                      color: StrataTheme.gray,
                      fontSize: 13,
                    ),
                  ),
                ),
              if (model.suggestions?.warnings.isNotEmpty == true)
                ErrorNotice(model.suggestions!.warnings.join('\n')),
              const Divider(height: 32),
              _field('Ticket Number', _number),
              _field(
                'Net Weight (US Tons)',
                _tons,
                numeric: true,
                readOnly: _calculated,
                suffix: 'Ton',
                size: 30,
              ),
              Row(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Expanded(
                    child: _field(
                      'Ticket date',
                      _date,
                      readOnly: true,
                      onTap: () async {
                        final d = await showDatePicker(
                          context: context,
                          initialDate: DateTime.now(),
                          firstDate: DateTime(2000),
                          lastDate: DateTime.now().add(const Duration(days: 1)),
                        );
                        if (d != null && mounted) {
                          _date.text = DateFormat('MM/dd/yyyy').format(d);
                          setState(() => model.changed());
                        }
                      },
                    ),
                  ),
                  const SizedBox(width: 12),
                  Expanded(
                    child: _field(
                      'Ticket time',
                      _time,
                      readOnly: true,
                      onTap: () async {
                        final t = await showTimePicker(
                          context: context,
                          initialTime: TimeOfDay.now(),
                        );
                        if (t != null && mounted) {
                          _time.text =
                              '${t.hour.toString().padLeft(2, '0')}:${t.minute.toString().padLeft(2, '0')}';
                          setState(() => model.changed());
                        }
                      },
                    ),
                  ),
                ],
              ),
              ExpansionTile(
                title: const Text('Scale weights (optional)'),
                tilePadding: EdgeInsets.zero,
                children: [
                  TextField(
                    controller: _gross,
                    onChanged: (_) => _weights(),
                    keyboardType: const TextInputType.numberWithOptions(
                      decimal: true,
                    ),
                    inputFormatters: [
                      FilteringTextInputFormatter.allow(RegExp(r'[0-9.]')),
                    ],
                    decoration: const InputDecoration(
                      labelText: 'Gross weight (lb)',
                    ),
                  ),
                  const SizedBox(height: 12),
                  TextField(
                    controller: _tare,
                    onChanged: (_) => _weights(),
                    keyboardType: const TextInputType.numberWithOptions(
                      decimal: true,
                    ),
                    inputFormatters: [
                      FilteringTextInputFormatter.allow(RegExp(r'[0-9.]')),
                    ],
                    decoration: const InputDecoration(
                      labelText: 'Tare weight (lb)',
                    ),
                  ),
                  const Padding(
                    padding: EdgeInsets.symmetric(vertical: 12),
                    child: Text(
                      'Net = (gross − tare) / 2,000. Values are always validated on the server.',
                    ),
                  ),
                ],
              ),
              const SectionTitle('Ticket location'),
              if (model.location != null)
                SiteLink(
                  'Coordenadas',
                  '',
                  fence: {
                    'latitude': model.location!.latitude,
                    'longitude': model.location!.longitude,
                  },
                ),
              OutlinedButton.icon(
                onPressed: model.busy || model.saving ? null : model.locate,
                icon: const Icon(Icons.my_location),
                label: const Text('Use my location'),
              ),
              const SectionTitle('Summary'),
              DetailLine('Customer', text(model.job.order, 'customer')),
              DetailLine('Project / Order', model.job.title),
              DetailLine(
                'Dispatch Number',
                text(model.job.order, 'dispatchNumber'),
              ),
              SiteLink(
                'Pickup Site',
                text(model.job.order, 'pickup'),
                fence: jsonObject(model.job.order['pickupFence']),
              ),
              SiteLink(
                'Dropoff Site',
                text(model.job.order, 'delivery'),
                fence: jsonObject(model.job.order['deliveryFence']),
              ),
              DetailLine(
                'Driver / Equipment',
                '${model.job.driver} · ${text(model.job.job, 'truck', '—')}',
              ),
              if (model.photo?.ocrText.isNotEmpty == true)
                ExpansionTile(
                  title: const Text('Extracted text'),
                  tilePadding: EdgeInsets.zero,
                  children: [
                    SelectableText(
                      model.photo!.ocrText,
                      style: const TextStyle(fontSize: 12),
                    ),
                  ],
                ),
              CheckboxListTile(
                contentPadding: EdgeInsets.zero,
                controlAffinity: ListTileControlAffinity.leading,
                value: model.verified,
                onChanged: model.saving
                    ? null
                    : (v) => model.confirm(v ?? false),
                title: const Text(
                  'I verified the ticket information.',
                  style: TextStyle(fontSize: 14),
                ),
              ),
              const SizedBox(height: 10),
              FilledButton(
                onPressed: model.busy || model.saving ? null : _save,
                child: Text(model.saving ? 'Saving…' : 'Submit Ticket'),
              ),
              const SizedBox(height: 12),
              const Text(
                'Saved on this phone first and synced with Dispatch. Approval is a separate step.',
                style: TextStyle(fontSize: 12, color: StrataTheme.gray),
              ),
              const SizedBox(height: 24),
            ],
          ),
        ),
      ),
    ),
  );
}
