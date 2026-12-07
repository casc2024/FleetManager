import 'package:material_ui/material_ui.dart';

import '../core/app_config.dart';
import '../domain/models.dart';
import '../features/jobs/driver_view_model.dart';
import '../features/tickets/ticket_view_model.dart';
import 'ticket_screen.dart';
import 'widgets.dart';

class JobDetailsScreen extends StatelessWidget {
  const JobDetailsScreen(this.model, this.sessionId, {super.key});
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
          body: const Center(
            child: Text('Actualiza los trabajos para continuar.'),
          ),
        );
      }
      final job = matches.first;
      final action = {
        'Assigned': 'Aceptar trabajo',
        'Accepted': 'Iniciar trabajo',
        'In progress': 'Completar trabajo',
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
              if (job.cached)
                Padding(
                  padding: const EdgeInsets.symmetric(vertical: 10),
                  child: Text(
                    'Datos sin conexión del ${displayTime(job.fetchedAt.toIso8601String())}',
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
                            'El servidor registrará la hora de esta acción. Se requiere conexión.',
                            action: action,
                          )) {
                            await model.transition(job);
                          }
                        },
                  child: Text(action),
                ),
              const SizedBox(height: 12),
              if (job.canCapture)
                OutlinedButton.icon(
                  onPressed: () => _capture(context, job),
                  icon: const Icon(Icons.add_a_photo_outlined),
                  label: const Text('New Ticket'),
                ),
              const SectionTitle('Summary'),
              DetailLine('Customer', text(job.order, 'customer')),
              DetailLine('Driver', job.driver),
              DetailLine('Equipment', text(job.job, 'truck', 'Pendiente')),
              DetailLine('Material', text(job.order, 'material')),
              DetailLine('Fecha de servicio', text(job.order, 'serviceDate')),
              DetailLine(
                'Hora programada (US Central)',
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
              ),
              SiteLink(
                'Dropoff Site',
                text(job.order, 'delivery'),
                fence: jsonObject(job.order['deliveryFence']),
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
              const SectionTitle('Compartir ubicación'),
              Text(
                model.trackingSession == job.sessionId
                    ? 'GPS activo. ${model.lastFix == null ? 'Esperando una ubicación.' : 'Último punto: ${displayTime(model.lastFix!.toIso8601String())}'}'
                    : 'El GPS se inicia únicamente cuando lo solicitas.',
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
                onPressed: !job.canCapture
                    ? null
                    : () async {
                        if (model.trackingSession == job.sessionId) {
                          await model.stopTracking();
                          return;
                        }
                        if (await confirmAction(
                          context,
                          'Compartir ubicación del trabajo',
                          'Se guardarán puntos GPS y se enviarán a Dispatch. Puedes detenerlo aquí. Los permisos y el ahorro de batería pueden interrumpir el seguimiento.',
                          action: 'Iniciar GPS',
                        )) {
                          await model.startTracking(job);
                        }
                      },
              ),
              const SectionTitle('Mensajes'),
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
                      title: const Text('Mensaje a despacho'),
                      content: TextField(
                        controller: controller,
                        maxLength: 1600,
                        maxLines: 4,
                      ),
                      actions: [
                        TextButton(
                          onPressed: () => Navigator.pop(c),
                          child: const Text('Cancelar'),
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
                label: const Text('Enviar mensaje'),
              ),
              const SizedBox(height: 28),
            ],
          ),
        ),
      );
    },
  );
}
