import 'package:material_ui/material_ui.dart';

import '../core/app_config.dart';
import '../domain/models.dart';
import '../features/jobs/driver_view_model.dart';
import '../features/tickets/ticket_view_model.dart';
import 'ticket_screen.dart';
import 'widgets.dart';

class JobDetailsScreen extends StatelessWidget {
  const JobDetailsScreen(
    this.model,
    this.sessionId, {
    super.key,
    this.onOpenTicket,
  });
  final void Function(AssignedJob job, int ticketId)? onOpenTicket;
  final DriverViewModel model;
  final String sessionId;
  Future<void> _capture(BuildContext context, AssignedJob job) async {
    // Keep capture state for the entire route. Android activity returns and
    // background synchronization can invoke the route builder again.
    final ticket = TicketViewModel(
      model.repository,
      model.device,
      model.session(job.sessionId),
      job,
    );
    final saved = await Navigator.push<bool>(
      context,
      MaterialPageRoute(builder: (_) => TicketScreen(ticket)),
    );
    if (saved == true) {
      await model.updateQueue();
      await model.synchronize();
    }
  }

  @override
  Widget build(BuildContext context) => AnimatedBuilder(
    animation: model,
    builder: (context, _) {
      final matches = model.jobs.where((j) => j.sessionId == sessionId);
      if (matches.isEmpty) {
        return Scaffold(
          appBar: AppBar(title: const Text('Trabajo')),
          body: const Center(child: Text('Refresh jobs to continue.')),
        );
      }
      final job = matches.first;
      final action = {
        'Sent': 'Accept job',
        'Accepted': 'Start job',
        'In progress': 'Complete job',
        'Paused': 'Resume job',
      }[job.status];
      return Scaffold(
        appBar: AppBar(title: Text(job.orderNumber)),
        body: RefreshIndicator(
          onRefresh: model.refresh,
          child: ListView(
            padding: const EdgeInsets.all(20),
            children: [
              ErrorNotice(model.error),
              Text(job.title, style: Theme.of(context).textTheme.headlineSmall),
              const SizedBox(height: 10),
              Text(displayStatus(job.status)),
              Text(
                'Requested: ${number(job.job, 'requestedQuantity') ?? number(job.job, 'requestedLoads') ?? 0} ${text(job.job, 'orderUnit', 'load')}',
              ),
              Text(
                'Planned loads: ${number(job.job, 'plannedLoads') ?? number(job.job, 'requestedLoads') ?? 0}',
              ),
              if (job.cached)
                Padding(
                  padding: const EdgeInsets.symmetric(vertical: 10),
                  child: Text(
                    'Offline data from ${displayTime(job.fetchedAt.toIso8601String())}',
                  ),
                ),
              if (action != null)
                FilledButton(
                  onPressed: model.busy
                      ? null
                      : () async {
                          if (await confirmAction(
                            context,
                            action,
                            'The server will record the time of this action. A connection is required.',
                            action: action,
                          )) {
                            await model.transition(job);
                          }
                        },
                  child: Text(action),
                ),
              if (job.status == 'Sent')
                TextButton(
                  onPressed: model.busy || job.cached
                      ? null
                      : () async {
                          if (await confirmAction(
                            context,
                            'Decline job',
                            'Decline this dispatch request?',
                            action: 'Decline',
                          )) {
                            await model.transition(job, target: 'Declined');
                          }
                        },
                  child: const Text('Decline Job'),
                ),
              if (job.status == 'In progress')
                OutlinedButton(
                  onPressed: model.busy || job.cached
                      ? null
                      : () => model.transition(job, target: 'Paused'),
                  child: const Text('Pause Job'),
                ),
              const SizedBox(height: 12),
              if (job.canCapture &&
                  (job.assignedLoads == null ||
                      job.activeTicketCount +
                              model.pending
                                  .where(
                                    (op) =>
                                        op.sessionId == job.sessionId &&
                                        op.kind == 'ticket',
                                  )
                                  .length <
                          job.assignedLoads!))
                OutlinedButton.icon(
                  onPressed: () => _capture(context, job),
                  icon: const Icon(Icons.add_a_photo_outlined),
                  label: const Text('New Ticket'),
                ),
              const SectionTitle('Summary'),
              DetailLine('Customer', text(job.order, 'customer')),
              DetailLine('Driver', job.driver),
              DetailLine('Equipment', text(job.job, 'truck', 'Pending')),
              DetailLine('Material', text(job.order, 'material')),
              DetailLine('Service date', text(job.order, 'serviceDate')),
              DetailLine(
                'Scheduled time (US Central)',
                text(
                  job.job,
                  'scheduledStart',
                  text(job.order, 'scheduledStart'),
                ),
              ),
              SiteLink(
                'Pickup Site',
                text(job.order, 'pickup'),
                fence: jsonObject(job.order['pickupFence']),
                fullAddress: text(job.order, 'pickupAddress'),
              ),
              SiteLink(
                'Dropoff Site',
                text(job.order, 'delivery'),
                fence: jsonObject(job.order['deliveryFence']),
                fullAddress: text(job.order, 'deliveryAddress'),
              ),
              DetailLine('Contacto origen', text(job.order, 'pickupContact')),
              DetailLine(
                'Contacto destino',
                text(job.order, 'deliveryContact'),
              ),
              if (text(job.order, 'instructions').isNotEmpty)
                DetailLine('Instrucciones', text(job.order, 'instructions')),
              if (text(job.order, 'driverNotes').isNotEmpty)
                DetailLine(
                  'Notas para el chofer',
                  text(job.order, 'driverNotes'),
                ),
              const SectionTitle('Tickets'),
              if (job.tickets.isEmpty) const Text('No tickets yet.'),
              for (final ticket in job.tickets)
                Card(
                  child: ListTile(
                    title: Text('Ticket #${text(ticket, 'ticketNumber')}'),
                    subtitle: Text(
                      '${number(ticket, 'netTons')?.toStringAsFixed(3) ?? '—'} Ton · ${displayStatus(text(ticket, 'status'))}',
                    ),
                    trailing: ticket['hasPhoto'] == true
                        ? const Icon(Icons.image_outlined)
                        : null,
                    onTap: ticket['hasPhoto'] == true && onOpenTicket != null
                        ? () =>
                              onOpenTicket!(job, (ticket['id'] as num).toInt())
                        : null,
                  ),
                ),
              const SectionTitle('Share location'),
              Text(
                model.trackingSession == job.sessionId
                    ? 'GPS active. ${model.lastFix == null ? 'Waiting for a location.' : 'Last point: ${displayTime(model.lastFix!.toIso8601String())}'}'
                    : 'GPS starts only when you request it.',
              ),
              const SizedBox(height: 12),
              OutlinedButton.icon(
                icon: Icon(
                  model.trackingSession == job.sessionId
                      ? Icons.location_off
                      : Icons.my_location,
                ),
                label: Text(
                  model.trackingSession == job.sessionId
                      ? 'Detener GPS'
                      : 'Iniciar GPS',
                ),
                onPressed: !job.executionActive
                    ? null
                    : () async {
                        if (model.trackingSession == job.sessionId) {
                          await model.stopTracking();
                          return;
                        }
                        if (await confirmAction(
                          context,
                          'Share job location',
                          'GPS points will be saved and sent to Dispatch. You can stop it here. Permissions and battery saving can interrupt tracking.',
                          action: 'Iniciar GPS',
                        )) {
                          await model.startTracking(job);
                        }
                      },
              ),
              const SectionTitle('Messages with Dispatch'),
              if (job.messages.isEmpty)
                const Text(
                  'No messages yet. Send a message to Dispatch below.',
                ),
              for (final message in job.messages)
                Card(
                  child: Padding(
                    padding: const EdgeInsets.all(14),
                    child: Column(
                      crossAxisAlignment: CrossAxisAlignment.start,
                      children: [
                        Text(
                          text(message, 'sender'),
                          style: const TextStyle(fontWeight: FontWeight.bold),
                        ),
                        const SizedBox(height: 6),
                        Text(text(message, 'body')),
                        const SizedBox(height: 6),
                        Text(
                          displayTime(message['created_at']),
                          style: const TextStyle(fontSize: 12),
                        ),
                      ],
                    ),
                  ),
                ),
              OutlinedButton.icon(
                onPressed: () async {
                  final controller = TextEditingController();
                  final message = await showDialog<String>(
                    context: context,
                    builder: (c) => AlertDialog(
                      title: const Text('Message to dispatch'),
                      content: TextField(
                        controller: controller,
                        maxLength: 1600,
                        maxLines: 4,
                      ),
                      actions: [
                        TextButton(
                          onPressed: () => Navigator.pop(c),
                          child: const Text('Cancel'),
                        ),
                        FilledButton(
                          onPressed: () => Navigator.pop(c, controller.text),
                          child: const Text('Enviar'),
                        ),
                      ],
                    ),
                  );
                  controller.dispose();
                  if (message == null || message.trim().isEmpty) return;
                  try {
                    await model.repository.sendMessage(
                      model.session(sessionId),
                      message,
                    );
                    await model.refresh();
                  } on AppFailure catch (e) {
                    if (context.mounted) {
                      ScaffoldMessenger.of(context)
                          .showSnackBar(SnackBar(content: Text(e.message)));
                    }
                  }
                },
                icon: const Icon(Icons.message_outlined),
                label: const Text('Send message'),
              ),
              const SizedBox(height: 28),
            ],
          ),
        ),
      );
    },
  );
}
