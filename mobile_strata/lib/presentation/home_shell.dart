import 'dart:typed_data';

import 'package:material_ui/material_ui.dart';

import '../core/app_config.dart';
import '../domain/models.dart';
import '../features/jobs/driver_view_model.dart';
import '../features/tickets/ticket_view_model.dart';
import 'ticket_screen.dart';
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
  bool _allJobDates = false;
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
        title: Container(
          color: Colors.white,
          padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 4),
          child: Image.asset('assets/tervox-logo.webp', height: 26),
        ),
        actions: [
          if (model.notifications != null)
            IconButton(
              tooltip: 'Notifications',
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
            tooltip: 'Sync',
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
                          'Identify the driver once in Settings',
                          style: TextStyle(fontWeight: FontWeight.bold),
                        ),
                        const Text(
                          'After activating the driver, Dispatch requests will appear here as Pending.',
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
                    borderRadius: BorderRadius.circular(2),
                  ),
                  child: Text(
                    '${model.pending.length} local pending submissions · ${model.pending.where((p) => p.needsReview).length} need review',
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
      (n) => n['read'] != true && n['title'] == 'New job assigned',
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
                  'New job assigned',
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
                      child: const Text('View job'),
                    ),
                    TextButton(
                      onPressed: () => notices.markRead(text(item, 'id')),
                      child: const Text('Dismiss'),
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
    final today = DateTime.now();
    final result = model.jobs
        .where((job) => _allJobDates || job.isOnServiceDay(today))
        .toList();
    result.sort((a, b) {
      final priority = (a.status == 'Sent' ? 0 : 1).compareTo(
        b.status == 'Sent' ? 0 : 1,
      );
      return priority != 0 ? priority : b.id.compareTo(a.id);
    });
    return result;
  }

  Future<void> _acceptRequest(AssignedJob job) async {
    if (await confirmAction(
      context,
      'Accept request',
      'Accept job ${job.orderNumber} from Dispatch?',
      action: 'Accept',
    )) {
      await model.transition(job);
    }
  }

  List<Widget> _jobs() => [
    SectionTitle(
      _allJobDates
          ? 'Jobs · All dates'
          : 'Today’s jobs · ${serviceDateLabel(DateTime.now().toIso8601String())}',
    ),
    Wrap(
      spacing: 8,
      children: [
        ChoiceChip(
          label: const Text('Today'),
          selected: !_allJobDates,
          onSelected: (_) => setState(() => _allJobDates = false),
        ),
        ChoiceChip(
          label: const Text('All dates'),
          selected: _allJobDates,
          onSelected: (_) => setState(() => _allJobDates = true),
        ),
      ],
    ),
    const Text(
      'Dispatch requests appear automatically. Review and accept pending jobs.',
      style: TextStyle(color: StrataTheme.gray),
    ),
    const SizedBox(height: 18),
    if (_orderedJobs.isEmpty)
      const Text('No jobs for this date. New assignments will appear here.'),
    for (final job in _orderedJobs)
      Card(
        color: job.status == 'Sent' ? const Color(0xFFFFFCF0) : null,
        child: InkWell(
          borderRadius: BorderRadius.circular(3),
          onTap: () {
            model.select(job.sessionId);
            Navigator.push(
              context,
              MaterialPageRoute<void>(
                builder: (_) => JobDetailsScreen(
                  model,
                  job.sessionId,
                  onOpenTicket: _photo,
                ),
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
                      job.status == 'Sent'
                          ? 'Pending'
                          : displayStatus(job.status),
                      style: TextStyle(
                        fontSize: 12,
                        color: job.status == 'Sent'
                            ? const Color(0xFF966000)
                            : StrataTheme.gray,
                        fontWeight: job.status == 'Sent'
                            ? FontWeight.bold
                            : FontWeight.normal,
                      ),
                    ),
                  ],
                ),
                const SizedBox(height: 10),
                Text('Date: ${serviceDateLabel(job.serviceDate)}'),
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
                  '${text(job.order, 'material')} · ${text(job.job, 'truck', 'Truck pending')}',
                ),
                if (job.status == 'Sent') ...[
                  const SizedBox(height: 12),
                  const Text('Request pending your acceptance.'),
                  const SizedBox(height: 8),
                  FilledButton.icon(
                    onPressed: model.busy || job.cached
                        ? null
                        : () => _acceptRequest(job),
                    icon: const Icon(Icons.check),
                    label: const Text('Accept request'),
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
                            ? 'Local copy · ${displayTime(job.fetchedAt.toIso8601String())}'
                            : 'Data confirmed by Dispatch',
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
    final jobs = model.jobs
        .where((job) => job.isBeforeServiceDay(DateTime.now()))
        .toList();
    jobs.sort((a, b) {
      final date = b.serviceDate.compareTo(a.serviceDate);
      return date != 0 ? date : b.id.compareTo(a.id);
    });
    final queued = model.pending.where((p) => p.kind == 'ticket').toList();
    final gps = model.pending.where((p) => p.kind == 'location').toList();
    return [
      const SectionTitle('History'),
      if (queued.isNotEmpty)
        const Text(
          'Tickets saved on this phone',
          style: TextStyle(fontWeight: FontWeight.w600),
        ),
      for (final op in queued) _pendingTile(op),
      const SizedBox(height: 12),
      const Text('Previous jobs · Open a job to view its tickets.'),
      if (jobs.isEmpty) const Text('No jobs from previous days.'),
      for (var i = 0; i < jobs.length; i++) ...[
        if (i == 0 || jobs[i].serviceDate != jobs[i - 1].serviceDate)
          SectionTitle(serviceDateLabel(jobs[i].serviceDate)),
        Card(
          child: ListTile(
            title: Text(jobs[i].orderNumber),
            subtitle: Text(
              '${jobs[i].title}\n${text(jobs[i].order, 'pickup')} → ${text(jobs[i].order, 'delivery')}\nDate: ${serviceDateLabel(jobs[i].serviceDate)} · ${displayStatus(jobs[i].status)} · ${jobs[i].activeTicketCount} ticket(s)',
            ),
            isThreeLine: true,
            trailing: const Icon(Icons.chevron_right),
            onTap: () {
              final job = jobs[i];
              model.select(job.sessionId);
              Navigator.push(
                context,
                MaterialPageRoute<void>(
                  builder: (_) => JobDetailsScreen(
                    model,
                    job.sessionId,
                    onOpenTicket: _photo,
                  ),
                ),
              );
            },
          ),
        ),
      ],
      if (gps.isNotEmpty) ...[
        const SectionTitle('Pending GPS'),
        Text('${gps.length} points kept until receipt is confirmed.'),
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
            op.needsReview ? 'Needs review' : 'Waiting for sync',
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
                    'Discard local submission?',
                    'This record will not be sent. This removes its pending copy from this phone.',
                    action: 'Discard',
                  )) {
                    await model.discard(op.id);
                  }
                },
                child: const Text('Discard'),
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
      'Hours recorded by the server when starting and completing the job. Corrections are handled by dispatch.',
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
                'Start (phone local time)',
                displayTime(job.job['startAt']),
              ),
              DetailLine(
                'End (phone local time)',
                displayTime(job.job['endAt']),
              ),
              DetailLine(
                'Break recorded',
                '${number(job.job, 'breakMinutes')?.toStringAsFixed(0) ?? '0'} min',
              ),
              DetailLine(
                'Net hours',
                number(job.job, 'hours')?.toStringAsFixed(2) ?? 'Not recorded',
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
          title: Text('Linked driver: ${text(model.driver!, 'driverName')}'),
          subtitle: Text(
            'Servidor: ${Uri.tryParse(text(model.driver!, "origin"))?.host ?? "No server"}\n${model.driverVerified ? "Identity confirmed by Dispatch" : "Link not verified. Refresh with a connection."}',
          ),
          trailing: IconButton(
            tooltip: 'Unlink driver',
            icon: const Icon(Icons.link_off),
            onPressed: () async {
              if (await confirmAction(
                context,
                'Unlink driver?',
                'This phone will stop receiving new assignments.',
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
                title: const Text('Notifications'),
                subtitle: const Text(
                  'Dispatch messages, job changes and ticket reviews',
                ),
                value: notices.enabled,
                onChanged: notices.working ? null : notices.setEnabled,
              ),
              Text(
                notices.service.pushConfigured
                    ? 'Push configured. Requires connection, phone permission and registration with Dispatch.'
                    : 'Notices available while the app is open. Push with the app closed: Firebase setup pending.',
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
                                      'The notice could not be shown. Check the phone permission.',
                                    ),
                                  ),
                                );
                              }
                            }
                          },
                    child: const Text('Test notice'),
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
              'Connection to Dispatch',
              style: TextStyle(fontWeight: FontWeight.w600, fontSize: 17),
            ),
            const SizedBox(height: 10),
            const Text(
              'Driver identification is done once. Each new order arrives automatically in Jobs as Pending.',
            ),
            const SizedBox(height: 12),
            OutlinedButton.icon(
              onPressed: model.driver == null
                  ? () => showDriverActivation(context, model)
                  : null,
              icon: const Icon(Icons.add_link),
              label: Text(
                model.driver == null ? 'Identify driver' : 'Driver identified',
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
            tooltip: 'Disconnect job',
            icon: const Icon(Icons.link_off),
            onPressed: () async {
              if (await confirmAction(
                context,
                'Disconnect job?',
                'Pending submissions must be resolved before disconnecting.',
                action: 'Desconectar',
              )) {
                await model.disconnect(session.id);
              }
            },
          ),
        ),
      ),
    const SectionTitle('Sync and privacy'),
    const Text(
      'Pending tickets and points are encrypted before being saved locally. They are removed from the queue only when the server confirms receipt.',
    ),
    const SizedBox(height: 12),
    OutlinedButton.icon(
      onPressed: model.syncing ? null : () => model.synchronize(),
      icon: const Icon(Icons.sync),
      label: const Text('Sync now'),
    ),
    if (model.trackingSession != null)
      OutlinedButton.icon(
        onPressed: model.stopTracking,
        icon: const Icon(Icons.location_off),
        label: const Text('Detener GPS'),
      ),
    const SizedBox(height: 20),
    const Text(
      'TERVOX Driver 1.2.1\nAndroid / iOS\nHTTPS connection to the Dispatch API',
      style: TextStyle(color: StrataTheme.gray, fontSize: 12),
    ),
  ];
  Future<void> _correctTicket(AssignedJob job, int id, bool replace) async {
    final ticket = job.tickets.firstWhere((t) => number(t, 'id') == id);
    if (!await confirmAction(
      context,
      'Void ticket?',
      'The original photo and history will be kept. This frees its load for a new ticket that requires Dispatch approval.',
      action: replace ? 'Replace ticket' : 'Void ticket',
    )) {
      return;
    }
    try {
      await model.repository.voidTicket(
        model.session(job.sessionId),
        id,
        (number(ticket, 'revision') ?? 0).toInt(),
      );
      await model.refresh();
      if (!mounted) return;
      Navigator.pop(context);
      if (replace) {
        final updated = await model.repository.load(
          model.session(job.sessionId),
        );
        if (!mounted) return;
        final capture = TicketViewModel(
          model.repository,
          model.device,
          model.session(job.sessionId),
          updated,
        );
        final saved = await Navigator.push<bool>(
          context,
          MaterialPageRoute(builder: (_) => TicketScreen(capture)),
        );
        if (saved == true) {
          await model.updateQueue();
          await model.synchronize();
        }
      }
    } on AppFailure catch (e) {
      if (mounted) {
        ScaffoldMessenger.of(context)
            .showSnackBar(SnackBar(content: Text(e.message)));
      }
    }
  }

  Future<void> _photo(AssignedJob job, int id) async {
    final image = model.repository.photo(model.session(job.sessionId), id);
    await Navigator.push(
      context,
      MaterialPageRoute<void>(
        builder: (_) => Scaffold(
          appBar: AppBar(
            title: const Text('Original ticket'),
            actions: [
              if (job.tickets.any(
                    (t) =>
                        number(t, 'id') == id && text(t, 'status') != 'Voided',
                  ) &&
                  job.executionActive)
                PopupMenuButton<String>(
                  onSelected: (action) =>
                      _correctTicket(job, id, action == 'replace'),
                  itemBuilder: (_) => const [
                    PopupMenuItem(
                      value: 'replace',
                      child: Text('Replace ticket'),
                    ),
                    PopupMenuItem(value: 'void', child: Text('Void ticket')),
                  ],
                ),
            ],
          ),
          body: FutureBuilder<Uint8List>(
            future: image,
            builder: (context, snapshot) {
              if (snapshot.hasError) {
                return const Center(
                  child: Text(
                    'The image could not be downloaded. Check your connection.',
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
