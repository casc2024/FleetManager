import 'package:material_ui/material_ui.dart';

import '../features/jobs/driver_view_model.dart';
import '../domain/models.dart';
import 'job_details_screen.dart';
import 'widgets.dart';

class NotificationsScreen extends StatelessWidget {
  const NotificationsScreen(this.model, {super.key});
  final DriverViewModel model;
  @override
  Widget build(BuildContext context) {
    final notices = model.notifications!;
    return AnimatedBuilder(
      animation: notices,
      builder: (context, _) => Scaffold(
        appBar: AppBar(
          title: const Text('Notificaciones'),
          actions: [
            TextButton(
              onPressed: notices.unread == 0 ? null : notices.readAll,
              child: const Text('Marcar leídas'),
            ),
          ],
        ),
        body: RefreshIndicator(
          onRefresh: model.refresh,
          child: ListView(
            physics: const AlwaysScrollableScrollPhysics(),
            padding: const EdgeInsets.all(16),
            children: [
              if (notices.items.isEmpty)
                const Padding(
                  padding: EdgeInsets.all(24),
                  child: Text('No tienes notificaciones nuevas.'),
                ),
              for (final item in notices.items)
                Card(
                  child: ListTile(
                    leading: Icon(
                      item['read'] == true
                          ? Icons.notifications_none
                          : Icons.notifications_active_outlined,
                    ),
                    title: Text(text(item, 'title')),
                    subtitle: Text(
                      '${text(item, 'body')}\n${displayTime(item['createdAt'])}',
                    ),
                    isThreeLine: true,
                    onTap: () async {
                      await notices.markRead(text(item, 'id'));
                      if (!context.mounted) return;
                      final id = text(item, 'sessionId');
                      if (model.jobs.any((j) => j.sessionId == id)) {
                        Navigator.push(
                          context,
                          MaterialPageRoute<void>(
                            builder: (_) => JobDetailsScreen(model, id),
                          ),
                        );
                      } else {
                        ScaffoldMessenger.of(context).showSnackBar(
                          const SnackBar(
                            content: Text('Este trabajo ya no está conectado.'),
                          ),
                        );
                      }
                    },
                  ),
                ),
            ],
          ),
        ),
      ),
    );
  }
}
