import 'dart:typed_data';

import 'package:material_ui/material_ui.dart';

import '../domain/models.dart';
import '../features/jobs/driver_view_model.dart';
import 'driver_activation.dart';
import 'job_details_screen.dart';
import 'theme.dart';
import 'widgets.dart';
import 'notifications_screen.dart';

class HomeShell extends StatefulWidget {
  const HomeShell(this.model, {super.key});
  final DriverViewModel model;
  @override
  State<HomeShell> createState() => _HomeShellState();
}

class _HomeShellState extends State<HomeShell> with WidgetsBindingObserver {
  int _index = 0;
  DriverViewModel get model => widget.model;
  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    model.notifications?.addListener(_notificationTap);
    WidgetsBinding.instance.addPostFrameCallback((_) => _notificationTap());
  }

  @override
  void dispose() {
    WidgetsBinding.instance.removeObserver(this);
    model.notifications?.removeListener(_notificationTap);
    super.dispose();
  }

  void _notificationTap() {
    final notices = model.notifications;
    if (!mounted || notices?.tappedSession == null) return;
    final session = notices!.tappedSession!;
    notices.tappedSession = null;
    WidgetsBinding.instance.addPostFrameCallback((_) async {
      if (!mounted) return;
      await model.refresh();
      if (!mounted) return;
      if (model.jobs.any((j) => j.sessionId == session)) {
        Navigator.push(
          context,
          MaterialPageRoute<void>(
            builder: (_) => JobDetailsScreen(model, session),
          ),
        );
      } else {
        Navigator.push(
          context,
          MaterialPageRoute<void>(builder: (_) => NotificationsScreen(model)),
        );
      }
    });
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    if (state == AppLifecycleState.resumed) model.synchronize(quiet: true);
  }

  @override
  Widget build(BuildContext context) => AnimatedBuilder(
    animation: model,
    builder: (context, _) => Scaffold(
      appBar: AppBar(
        title: const Text('STRATA Driver'),
        actions: [
          if (model.notifications != null)
            IconButton(
              tooltip: 'Notificaciones',
              icon: Badge(
                isLabelVisible: model.notifications!.unread > 0,
                label: Text('${model.notifications!.unread}'),
                child: const Icon(Icons.notifications_outlined),
              ),
              onPressed: () => Navigator.push(
                context,
                MaterialPageRoute<void>(
                  builder: (_) => NotificationsScreen(model),
                ),
              ),
            ),
          IconButton(
            tooltip: 'Sincronizar',
            onPressed: model.syncing ? null : () => model.synchronize(),
            icon: model.syncing
                ? const SizedBox(
                    width: 20,
                    height: 20,
                    child: CircularProgressIndicator(
                      strokeWidth: 2,
                      color: Colors.white,
                    ),
                  )
                : const Icon(Icons.sync),
          ),
          IconButton(
            tooltip: 'Settings',
            onPressed: () => setState(() => _index = 3),
            icon: const Icon(Icons.settings_outlined),
          ),
        ],
      ),
      body: SafeArea(
        child: RefreshIndicator(
          onRefresh: model.refresh,
          child: ListView(
            physics: const AlwaysScrollableScrollPhysics(),
            padding: const EdgeInsets.all(20),
            children: [
              if (model.busy) const LinearProgressIndicator(),
              ErrorNotice(model.error),
              ..._assignmentBanner(),
              if (model.driver == null && model.notifications != null)
                Card(
                  child: Padding(
                    padding: const EdgeInsets.all(14),
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        const Text(
                          'Identifica al conductor una sola vez en Settings',
                          style: TextStyle(fontWeight: FontWeight.bold),
                        ),
                        const Text(
                          'Después de activar el conductor, las solicitudes de Dispatch aparecerán aquí en estado Pendiente.',
                        ),
                        TextButton(
                          onPressed: () => setState(() => _index = 3),
                          child: const Text('Ir a Settings'),
                        ),
                      ],
                    ),
                  ),
                ),
              if (model.notice != null)
                Padding(
                  padding: const EdgeInsets.only(bottom: 12),
                  child: Text(
                    model.notice!,
                    style: const TextStyle(color: StrataTheme.green),
                  ),
                ),
              if (model.pending.isNotEmpty)
                Container(
                  padding: const EdgeInsets.all(12),
                  margin: const EdgeInsets.only(bottom: 18),
                  decoration: BoxDecoration(
                    color: const Color(0xFFFFF7DA),
                    borderRadius: BorderRadius.circular(10),
                  ),
                  child: Text(
                    '${model.pending.length} envíos locales pendientes · ${model.pending.where((p) => p.needsReview).length} requieren revisión',
                  ),
                ),
              ...switch (_index) {
                0 => _jobs(),
                1 => _history(),
                2 => _timesheets(),
                _ => _settings(),
              },
              const SizedBox(height: 30),
            ],
          ),
        ),
      ),
      bottomNavigationBar: NavigationBar(
        selectedIndex: _index,
        onDestinationSelected: (i) => setState(() => _index = i),
        destinations: const [
          NavigationDestination(
            icon: Icon(Icons.local_shipping_outlined),
            label: 'Jobs',
          ),
          NavigationDestination(icon: Icon(Icons.history), label: 'History'),
          NavigationDestination(
            icon: Icon(Icons.schedule),
            label: 'Timesheets',
          ),
          NavigationDestination(
            icon: Icon(Icons.settings_outlined),
            label: 'Settings',
          ),
        ],
      ),
    ),
  );
  List<Widget> _assignmentBanner() {
    final notices = model.notifications;
    if (notices == null) return [];
    final unread = notices.items.where(
      (n) => n['read'] != true && n['title'] == 'Nuevo trabajo asignado',
    );
    if (unread.isEmpty) return [];
    final item = unread.first;
    return [
      Semantics(
        liveRegion: true,
        child: Card(
          color: const Color(0xFFEAF8F1),
          child: Padding(
            padding: const EdgeInsets.all(16),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                const Text(
                  'Nuevo trabajo asignado',
                  style: TextStyle(fontWeight: FontWeight.bold, fontSize: 18),
                ),
                Text(text(item, 'body')),
                Wrap(
                  spacing: 10,
                  children: [
                    TextButton(
                      onPressed: () async {
                        await model.refresh();
                        if (!mounted) return;
                        final session = text(item, 'sessionId');
                        await notices.markRead(text(item, 'id'));
                        if (!mounted) return;
                        if (model.jobs.any((j) => j.sessionId == session)) {
                          Navigator.push(
                            context,
                            MaterialPageRoute<void>(
                              builder: (_) => JobDetailsScreen(model, session),
                            ),
                          );
                        } else {
                          Navigator.push(
                            context,
                            MaterialPageRoute<void>(
                              builder: (_) => NotificationsScreen(model),
                            ),
                          );
                        }
                      },
                      child: const Text('Ver trabajo'),
                    ),
                    TextButton(
                      onPressed: () => notices.markRead(text(item, 'id')),
                      child: const Text('Cerrar aviso'),
                    ),
                  ],
                ),
              ],
            ),
          ),
        ),
      ),
    ];
  }

  List<AssignedJob> get _orderedJobs {
    final result = [...model.jobs];
    result.sort((a, b) {
      final priority = (a.status == 'Assigned' ? 0 : 1).compareTo(
        b.status == 'Assigned' ? 0 : 1,
      );
      return priority != 0 ? priority : b.id.compareTo(a.id);
    });
    return result;
  }

  Future<void> _acceptRequest(AssignedJob job) async {
    if (await confirmAction(
      context,
      'Aceptar solicitud',
      '¿Aceptar el trabajo ${job.orderNumber} de Dispatch?',
      action: 'Aceptar',
    )) {
      await model.transition(job);
    }
  }

  List<Widget> _jobs() => [
    const SectionTitle('Jobs'),
    const Text(
      'Las solicitudes de Dispatch aparecen automáticamente. Revisa y acepta los trabajos pendientes.',
      style: TextStyle(color: StrataTheme.gray),
    ),
    const SizedBox(height: 18),
    if (model.jobs.isEmpty)
      const Text(
        'No hay solicitudes pendientes. Las nuevas asignaciones aparecerán aquí.',
      ),
    for (final job in _orderedJobs)
      Card(
        color: job.status == 'Assigned' ? const Color(0xFFFFFCF0) : null,
        child: InkWell(
          borderRadius: BorderRadius.circular(14),
          onTap: () {
            model.select(job.sessionId);
            Navigator.push(
              context,
              MaterialPageRoute<void>(
                builder: (_) => JobDetailsScreen(model, job.sessionId),
              ),
            );
          },
          child: Padding(
            padding: const EdgeInsets.all(18),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Row(
                  children: [
                    Expanded(
                      child: Text(
                        job.orderNumber,
                        style: const TextStyle(
                          color: StrataTheme.green,
                          fontWeight: FontWeight.w600,
                        ),
                      ),
                    ),
                    Text(
                      job.status == 'Assigned'
                          ? 'Pendiente'
                          : displayStatus(job.status),
                      style: TextStyle(
                        fontSize: 12,
                        color: job.status == 'Assigned'
                            ? const Color(0xFF966000)
                            : StrataTheme.gray,
                        fontWeight: job.status == 'Assigned'
                            ? FontWeight.bold
                            : FontWeight.normal,
                      ),
                    ),
                  ],
                ),
                const SizedBox(height: 10),
                Text(
                  job.title,
                  style: const TextStyle(
                    fontSize: 20,
                    fontWeight: FontWeight.w600,
                    color: StrataTheme.navy,
                  ),
                ),
                const SizedBox(height: 10),
                Text(
                  '${text(job.order, 'pickup')} → ${text(job.order, 'delivery')}',
                ),
                const SizedBox(height: 10),
                Text(
                  '${text(job.order, 'material')} · ${text(job.job, 'truck', 'Camión pendiente')}',
                ),
                if (job.status == 'Assigned') ...[
                  const SizedBox(height: 12),
                  const Text('Solicitud pendiente de tu aceptación.'),
                  const SizedBox(height: 8),
                  FilledButton.icon(
                    onPressed: model.busy || job.cached
                        ? null
                        : () => _acceptRequest(job),
                    icon: const Icon(Icons.check),
                    label: const Text('Aceptar solicitud'),
                  ),
                ],
                const SizedBox(height: 12),
                Row(
                  children: [
                    Icon(
                      job.cached ? Icons.cloud_off : Icons.cloud_done_outlined,
                      size: 16,
                      color: StrataTheme.gray,
                    ),
                    const SizedBox(width: 6),
                    Expanded(
                      child: Text(
                        job.cached
                            ? 'Copia local · ${displayTime(job.fetchedAt.toIso8601String())}'
                            : 'Datos confirmados por Dispatch',
                        style: const TextStyle(
                          fontSize: 12,
                          color: StrataTheme.gray,
                        ),
                      ),
                    ),
                    const Icon(Icons.chevron_right),
                  ],
                ),
              ],
            ),
          ),
        ),
      ),
  ];
  List<Widget> _history() {
    final tickets = [
      for (final job in model.jobs)
        for (final ticket in job.tickets) (job: job, ticket: ticket),
    ];
    tickets.sort(
      (a, b) =>
          text(b.ticket, 'createdAt').compareTo(text(a.ticket, 'createdAt')),
    );
    final queued = model.pending.where((p) => p.kind == 'ticket').toList();
    final gps = model.pending.where((p) => p.kind == 'location').toList();
    return [
      const SectionTitle('History'),
      if (queued.isNotEmpty)
        const Text(
          'Tickets guardados en este teléfono',
          style: TextStyle(fontWeight: FontWeight.w600),
        ),
      for (final op in queued) _pendingTile(op),
      const SizedBox(height: 12),
      const Text(
        'Tickets confirmados por Dispatch',
        style: TextStyle(fontWeight: FontWeight.w600),
      ),
      const SizedBox(height: 12),
      if (tickets.isEmpty) const Text('Todavía no hay tickets confirmados.'),
      for (final entry in tickets)
        Card(
          child: Padding(
            padding: const EdgeInsets.all(16),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text(
                  'Ticket # ${text(entry.ticket, 'ticketNumber')}',
                  style: const TextStyle(
                    fontWeight: FontWeight.w600,
                    fontSize: 17,
                  ),
                ),
                const SizedBox(height: 6),
                Text(
                  '${number(entry.ticket, 'netTons')?.toStringAsFixed(3) ?? '—'} Ton · ${displayStatus(text(entry.ticket, 'status'))}',
                ),
                const SizedBox(height: 6),
                Text(
                  '${entry.job.title}\n${displayTime(entry.ticket['createdAt'])}',
                  style: const TextStyle(color: StrataTheme.gray, fontSize: 12),
                ),
                if (entry.ticket['hasPhoto'] == true)
                  TextButton.icon(
                    onPressed: () =>
                        _photo(entry.job, (entry.ticket['id'] as num).toInt()),
                    icon: const Icon(Icons.image_outlined),
                    label: const Text('Ver imagen original'),
                  ),
              ],
            ),
          ),
        ),
      if (gps.isNotEmpty) ...[
        const SectionTitle('GPS pendiente'),
        Text('${gps.length} puntos conservados hasta confirmar su recepción.'),
        for (final op in gps.where((p) => p.needsReview).take(10))
          _pendingTile(op),
      ],
    ];
  }

  Widget _pendingTile(PendingOperation op) => Card(
    child: Padding(
      padding: const EdgeInsets.all(16),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(
            op.kind == 'ticket'
                ? 'Ticket # ${text(op.body, 'ticketNumber')}'
                : 'Punto GPS',
            style: const TextStyle(fontWeight: FontWeight.w600),
          ),
          const SizedBox(height: 6),
          Text(
            op.needsReview ? 'Requiere revisión' : 'Esperando sincronización',
            style: TextStyle(
              color: op.needsReview ? Colors.red.shade700 : StrataTheme.gray,
            ),
          ),
          Text(
            displayTime(op.createdAt.toIso8601String()),
            style: const TextStyle(fontSize: 12),
          ),
          if (op.error != null)
            Padding(
              padding: const EdgeInsets.only(top: 8),
              child: Text(op.error!),
            ),
          Wrap(
            spacing: 8,
            children: [
              TextButton(
                onPressed: model.syncing ? null : () => model.retry(op.id),
                child: const Text('Reintentar'),
              ),
              TextButton(
                onPressed: () async {
                  if (await confirmAction(
                    context,
                    '¿Descartar envío local?',
                    'No se enviará este registro. Esta acción elimina su copia pendiente de este teléfono.',
                    action: 'Descartar',
                  )) {
                    await model.discard(op.id);
                  }
                },
                child: const Text('Descartar'),
              ),
            ],
          ),
        ],
      ),
    ),
  );
  List<Widget> _timesheets() => [
    const SectionTitle('Timesheets'),
    const Text(
      'Horas registradas por el servidor al iniciar y completar el trabajo. Las correcciones se gestionan con despacho.',
      style: TextStyle(color: StrataTheme.gray),
    ),
    const SizedBox(height: 18),
    for (final job in model.jobs)
      Card(
        child: Padding(
          padding: const EdgeInsets.all(18),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text(
                job.title,
                style: const TextStyle(
                  fontWeight: FontWeight.w600,
                  fontSize: 17,
                ),
              ),
              const SizedBox(height: 14),
              DetailLine(
                'Inicio (hora de este teléfono)',
                displayTime(job.job['startAt']),
              ),
              DetailLine(
                'Fin (hora de este teléfono)',
                displayTime(job.job['endAt']),
              ),
              DetailLine(
                'Descanso registrado',
                '${number(job.job, 'breakMinutes')?.toStringAsFixed(0) ?? '0'} min',
              ),
              DetailLine(
                'Horas netas',
                number(job.job, 'hours')?.toStringAsFixed(2) ?? 'Sin registrar',
              ),
            ],
          ),
        ),
      ),
  ];
  List<Widget> _settings() => [
    const SectionTitle('Settings'),
    if (model.driver != null)
      Card(
        child: ListTile(
          title: Text(
            'Conductor vinculado: ${text(model.driver!, 'driverName')}',
          ),
          subtitle: Text(
            'Servidor: ${Uri.tryParse(text(model.driver!, "origin"))?.host ?? "Sin servidor"}\n${model.driverVerified ? "Identidad confirmada por Dispatch" : "Vinculación sin verificar. Actualiza con conexión."}',
          ),
          trailing: IconButton(
            tooltip: 'Desvincular conductor',
            icon: const Icon(Icons.link_off),
            onPressed: () async {
              if (await confirmAction(
                context,
                '¿Desvincular conductor?',
                'Este teléfono dejará de recibir sus nuevas asignaciones.',
                action: 'Desvincular',
              )) {
                await model.unpairDriver();
              }
            },
          ),
        ),
      ),
    if (model.notifications case final notices?)
      Card(
        child: Padding(
          padding: const EdgeInsets.all(18),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              SwitchListTile(
                contentPadding: EdgeInsets.zero,
                title: const Text('Notificaciones'),
                subtitle: const Text(
                  'Mensajes de despacho, cambios del trabajo y revisión de tickets',
                ),
                value: notices.enabled,
                onChanged: notices.working ? null : notices.setEnabled,
              ),
              Text(
                notices.service.pushConfigured
                    ? 'Push configurado. Requiere conexión, permiso del teléfono y registro con Dispatch.'
                    : 'Avisos disponibles con la app activa. Push con la app cerrada: pendiente de configurar Firebase.',
              ),
              ErrorNotice(notices.error),
              Wrap(
                spacing: 10,
                children: [
                  OutlinedButton(
                    onPressed: !notices.enabled || notices.working
                        ? null
                        : () async {
                            try {
                              await notices.test();
                            } catch (_) {
                              if (mounted) {
                                ScaffoldMessenger.of(context).showSnackBar(
                                  const SnackBar(
                                    content: Text(
                                      'No se pudo mostrar el aviso. Revisa el permiso del teléfono.',
                                    ),
                                  ),
                                );
                              }
                            }
                          },
                    child: const Text('Probar aviso'),
                  ),
                  if (notices.service.pushConfigured)
                    OutlinedButton(
                      onPressed: notices.enabled ? notices.register : null,
                      child: const Text('Reintentar registro push'),
                    ),
                ],
              ),
            ],
          ),
        ),
      ),
    Card(
      child: Padding(
        padding: const EdgeInsets.all(18),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            const Text(
              'Conexión con Dispatch',
              style: TextStyle(fontWeight: FontWeight.w600, fontSize: 17),
            ),
            const SizedBox(height: 10),
            const Text(
              'La identificación del conductor se realiza una sola vez. Cada nueva orden llega automáticamente a Jobs como Pendiente.',
            ),
            const SizedBox(height: 12),
            OutlinedButton.icon(
              onPressed: model.driver == null
                  ? () => showDriverActivation(context, model)
                  : null,
              icon: const Icon(Icons.add_link),
              label: Text(
                model.driver == null
                    ? 'Identificar conductor'
                    : 'Conductor identificado',
              ),
            ),
          ],
        ),
      ),
    ),
    for (final session in model.sessions)
      Card(
        child: ListTile(
          title: Text(session.label),
          subtitle: Text(session.link.origin.host),
          trailing: IconButton(
            tooltip: 'Desconectar trabajo',
            icon: const Icon(Icons.link_off),
            onPressed: () async {
              if (await confirmAction(
                context,
                '¿Desconectar trabajo?',
                'Los envíos pendientes deben resolverse antes de desconectar.',
                action: 'Desconectar',
              )) {
                await model.disconnect(session.id);
              }
            },
          ),
        ),
      ),
    const SectionTitle('Sincronización y privacidad'),
    const Text(
      'Los tickets y puntos pendientes se cifran antes de guardarse localmente. Se eliminan de la cola solo cuando el servidor confirma su recepción.',
    ),
    const SizedBox(height: 12),
    OutlinedButton.icon(
      onPressed: model.syncing ? null : () => model.synchronize(),
      icon: const Icon(Icons.sync),
      label: const Text('Sincronizar ahora'),
    ),
    if (model.trackingSession != null)
      OutlinedButton.icon(
        onPressed: model.stopTracking,
        icon: const Icon(Icons.location_off),
        label: const Text('Detener GPS'),
      ),
    const SizedBox(height: 20),
    const Text(
      'STRATA Driver 1.2.1\nAndroid / iOS\nConexión HTTPS con la API de Dispatch',
      style: TextStyle(color: StrataTheme.gray, fontSize: 12),
    ),
  ];
  Future<void> _photo(AssignedJob job, int id) async {
    final image = model.repository.photo(model.session(job.sessionId), id);
    await Navigator.push(
      context,
      MaterialPageRoute<void>(
        builder: (_) => Scaffold(
          appBar: AppBar(title: const Text('Imagen original')),
          body: FutureBuilder<Uint8List>(
            future: image,
            builder: (context, snapshot) {
              if (snapshot.hasError) {
                return const Center(
                  child: Text(
                    'No se pudo descargar la imagen. Verifica tu conexión.',
                  ),
                );
              }
              if (!snapshot.hasData) {
                return const Center(child: CircularProgressIndicator());
              }
              return InteractiveViewer(
                minScale: .5,
                maxScale: 6,
                child: Center(
                  child: Image.memory(
                    snapshot.data!,
                    errorBuilder: (_, _, _) =>
                        const Text('Imagen no disponible.'),
                  ),
                ),
              );
            },
          ),
        ),
      ),
    );
  }
}
