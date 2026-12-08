import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:uuid/uuid.dart';

import '../../data/driver_api.dart';
import '../../data/encrypted_store.dart';
import '../../data/notification_service.dart';
import '../../domain/models.dart';
import '../../core/app_config.dart';

class DriverNotifications extends ChangeNotifier {
  DriverNotifications(this.store, this.api, this.service);
  final LocalStore store;
  final DriverApi api;
  final NotificationService service;
  Future<void> Function()? pullAssignments;
  VoidCallback? onAssignmentsReceived;
  List<Json> items = [];
  bool enabled = false, working = false;
  String? error, tappedSession;
  String _installation = '';
  Future<void> _queue = Future.value();
  bool _disposed = false;
  bool _registering = false;
  int get unread => items.where((e) => e['read'] != true).length;
  void _notify() {
    if (!_disposed) notifyListeners();
  }

  Future<void> initialize() async {
    final prefs = await store.read('notification', 'settings') ?? {};
    enabled = prefs['enabled'] == true;
    _installation = text(prefs, 'installationId');
    if (_installation.isEmpty) _installation = const Uuid().v4();
    items = (await store.read('notification', 'inbox'))?['items'] is List
        ? ((await store.read('notification', 'inbox'))!['items'] as List)
              .map(jsonObject)
              .toList()
        : [];
    await _saveSettings();
    try {
      await service.initialize(
        onTap: (id) {
          tappedSession = id;
          _notify();
        },
        onPush: (data) {
          unawaited(receivePush(data));
        },
        onTokenChanged: () {
          unawaited(register());
        },
      );
      if (enabled) unawaited(register());
    } catch (_) {
      error = 'No se pudieron iniciar los avisos del teléfono. Puedes reintentarlo desde Settings.';
    }
    _notify();
  }

  Future<void> _saveSettings() => store.write('notification', 'settings', {
    'enabled': enabled,
    'installationId': _installation,
  });
  Future<void> _saveInbox() =>
      store.write('notification', 'inbox', {'items': items});
  Future<void> setEnabled(bool value) async {
    if (working) return;
    working = true;
    error = null;
    _notify();
    try {
      if (value && !await service.requestPermission()) {
        error = 'Permiso de notificaciones no concedido. Habilítalo en los ajustes del teléfono.';
        return;
      }
      enabled = value;
      await _saveSettings();
      if (value) {
        await register();
      } else {
        await service.disablePush();
        await service.cancelAll();
        final binding = await store.read('driver_binding', 'current');
        if (binding != null) {
          await api.driverCall(
            Uri.parse(text(binding, 'origin')),
            path: '/push/disable',
            credential: text(binding, 'deviceToken'),
            body: {},
          );
        }
        if (service.pushConfigured) {
          for (final s in await store.sessions()) {
            await unregister(s);
          }
        }
      }
    } catch (_) {
      error = 'No se pudo actualizar la configuración de avisos. Reintenta con conexión.';
    } finally {
      working = false;
      _notify();
    }
  }

  Future<void> register() async {
    if (!enabled || !service.pushConfigured || _registering) return;
    _registering = true;
    try {
      final token = await service.token();
      if (token == null) {
        error = 'Esperando el registro del teléfono para recibir push. Reintenta con conexión.';
        _notify();
        return;
      }
      final binding = await store.read('driver_binding', 'current');
      if (binding == null) {
        throw const AppFailure(
          'Vincula tu conductor con el enlace de Dispatch para recibir nuevas asignaciones.',
        );
      }
      await api.driverCall(
        Uri.parse(text(binding, 'origin')),
        path: '/push',
        credential: text(binding, 'deviceToken'),
        body: {'registrationToken': token},
      );
      error = null;
      _notify();
    } on AppFailure catch (e) {
      error = e.message;
      _notify();
    } catch (_) {
      error = 'Push pendiente de registro con Dispatch. Reintenta la conexión desde Settings.';
      _notify();
    } finally {
      _registering = false;
    }
  }

  Future<void> unregister(DriverSession s) async {
    if (await store.read('driver_binding', 'current') != null) return;
    await api.call(
      s.link,
      path: '/notifications/unregister',
      body: {'installationId': _installation},
    );
  }

  // Serialized to prevent push/poll callbacks from overwriting the encrypted inbox.
  Future<void> _serialize(Future<void> Function() action) {
    final next = _queue.then((_) => action());
    _queue = next.catchError((Object _) {
      error = 'No se pudo guardar una notificación.';
      _notify();
    });
    return _queue;
  }

  Future<void> receivePush(Map<String, dynamic> data) async {
    if (data['type'] == 'job_assigned') {
      final binding = await store.read('driver_binding', 'current');
      if (binding == null ||
          text(binding, 'deviceId') != text(data, 'deviceId')) {
        return;
      }
      try {
        await pullAssignments?.call();
      } catch (_) {
        error =
            'Hay una asignación nueva. Actualiza con conexión para cargarla.';
        _notify();
      }
      final index = await store.read('assignment_index', text(data, 'jobId'));
      final sessionId =
          index != null && text(index, 'deviceId') == text(binding, 'deviceId')
          ? text(index, 'sessionId')
          : '';
      // The incoming push never contains a private job link. Refresh resolves it
      // through the authenticated driver feed before the screen can open it.
      onAssignmentsReceived?.call();
      await _serialize(
        () => _add(
          text(data, 'eventId'),
          sessionId,
          'Nuevo trabajo asignado',
          'Dispatch te asignó un nuevo trabajo. Actualiza para revisarlo.',
          show: data['opened'] != true,
        ),
      );
      if (data['opened'] == true) {
        tappedSession = sessionId;
        _notify();
      }
      return;
    }
    return _serialize(() async {
      final id = text(data, 'eventId'), session = text(data, 'sessionId');
      if (id.isEmpty ||
          id.length > 160 ||
          !(await store.sessions()).any((s) => s.id == session)) {
        return;
      }
      await _add(
        id,
        session,
        'Novedad de Dispatch',
        'Abre el trabajo para consultar los cambios.',
        show: enabled && data['opened'] != true,
      );
    });
  }

  Future<void> _add(
    String id,
    String session,
    String title,
    String body, {
    bool show = true,
  }) async {
    if (items.any((e) => e['id'] == id)) return;
    items.insert(0, {
      'id': id,
      'sessionId': session,
      'title': title,
      'body': body,
      'createdAt': DateTime.now().toUtc().toIso8601String(),
      'read': false,
    });
    items = items.take(100).toList();
    await _saveInbox();
    _notify();
    if (enabled && show) {
      try {
        await service.show(
          DateTime.now().millisecondsSinceEpoch % 2147483647,
          session,
        );
      } catch (_) {
        error = 'El aviso está en la bandeja, pero no pudo mostrarse en el teléfono.';
        _notify();
      }
    }
  }

  Future<void> observe(List<AssignedJob> jobs) => _serialize(() async {
    final binding = await store.read('driver_binding', 'current');
    for (final pending in await store.list('assignment_discovery')) {
      if (binding == null ||
          text(pending, 'deviceId') != text(binding, 'deviceId')) {
        continue;
      }
      final matching = jobs.where(
        (j) => j.sessionId == pending['sessionId'] && !j.cached,
      );
      if (matching.isEmpty) continue;
      if (!service.pushConfigured && matching.first.status == 'Assigned') {
        await _add(
          text(pending, 'id'),
          text(pending, 'sessionId'),
          'Nuevo trabajo asignado',
          'Dispatch te asignó ${matching.first.title}.',
        );
      }
      await store.delete('assignment_discovery', text(pending, 'id'));
    }
    for (final job in jobs.where((j) => !j.cached)) {
      final before = await store.read('notification_snapshot', job.sessionId);
      final messages = {
        for (final m in job.messages) text(m, 'id_message'): text(m, 'sender'),
      };
      final tickets = {
        for (final t in job.tickets) text(t, 'id'): text(t, 'status'),
      };
      if (before != null) {
        if (before['status'] != job.status ||
            before['revision'] != job.order['revision']) {
          await _add(
            'job:${job.sessionId}:${job.status}:${job.order['revision']}',
            job.sessionId,
            'Trabajo actualizado',
            'Dispatch actualizó ${job.title}.',
            show: !service.pushConfigured,
          );
        }
        final seenMessages = jsonObject(before['messages']);
        for (final m in job.messages) {
          final id = text(m, 'id_message');
          if (id.isNotEmpty &&
              !seenMessages.containsKey(id) &&
              !text(m, 'sender').startsWith('driver:')) {
            await _add(
              'message:${job.sessionId}:$id',
              job.sessionId,
              'Mensaje de Dispatch',
              text(m, 'body'),
              show: !service.pushConfigured,
            );
          }
        }
        final oldTickets = jsonObject(before['tickets']);
        for (final t in job.tickets) {
          final id = text(t, 'id'), status = text(t, 'status');
          if (id.isNotEmpty &&
              oldTickets[id] != status &&
              ['Approved', 'Rejected', 'Flagged'].contains(status)) {
            await _add(
              'ticket:${job.sessionId}:$id:$status:${t['revision']}',
              job.sessionId,
              'Ticket revisado',
              'Ticket ${text(t, 'ticketNumber')}: $status.',
              show: !service.pushConfigured,
            );
          }
        }
      }
      await store.write('notification_snapshot', job.sessionId, {
        'status': job.status,
        'revision': job.order['revision'],
        'messages': messages,
        'tickets': tickets,
      });
    }
  });
  Future<void> readAll() async {
    await _serialize(() async {
      for (final i in items) {
        i['read'] = true;
      }
      await _saveInbox();
      _notify();
    });
  }

  Future<void> clearInbox() => _serialize(() async {
    items = [];
    await _saveInbox();
    await service.cancelAll();
    _notify();
  });

  Future<void> markRead(String id) => _serialize(() async {
    for (final item in items.where((e) => e['id'] == id)) {
      item['read'] = true;
    }
    await _saveInbox();
    _notify();
  });

  Future<void> forget(String sessionId) => _serialize(() async {
    items.removeWhere((e) => e['sessionId'] == sessionId);
    await store.delete('notification_snapshot', sessionId);
    await _saveInbox();
    _notify();
  });
  Future<void> test() => service.show(0, '');
  @override
  void dispose() {
    _disposed = true;
    service.dispose();
    super.dispose();
  }
}
