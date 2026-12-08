import 'dart:convert';

import 'package:crypto/crypto.dart';
import 'package:flutter/foundation.dart';
import 'package:uuid/uuid.dart';

import '../core/app_config.dart';
import '../domain/driver_repository.dart';
import '../domain/models.dart';
import 'driver_api.dart';
import 'encrypted_store.dart';

class DriverRepositoryImpl implements DriverRepository {
  DriverRepositoryImpl(this.api, this.store, {this.uuid = const Uuid()});
  final DriverApi api;
  final LocalStore store;
  final Uuid uuid;
  Future<int>? _syncing;
  Future<void>? _assignments;
  @override
  Future<Json?> driverBinding() => store.read('driver_binding', 'current');
  @override
  Future<void> pairDriver(String value) async {
    if (await driverBinding() != null) {
      throw const AppFailure(
        'Desvincula el conductor actual antes de vincular otro.',
      );
    }
    if ((await pending()).isNotEmpty) {
      throw const AppFailure(
        'Sincroniza los envíos pendientes antes de vincular el conductor.',
      );
    }
    final uri = Uri.tryParse(value.trim());
    if (uri == null ||
        uri.scheme != 'https' ||
        uri.host.isEmpty ||
        uri.userInfo.isNotEmpty ||
        uri.hasQuery ||
        uri.hasFragment ||
        !RegExp(r'^/dispatch-driver-connect/[a-f0-9]{64}$')
            .hasMatch(uri.path)) {
      throw const AppFailure(
        'Pega el enlace HTTPS de vinculación del conductor generado en Dispatch.',
      );
    }
    final origin = uri.replace(path: '');
    final settings = await store.read('notification', 'settings') ?? {};
    final installation = text(settings, 'installationId').isEmpty
        ? uuid.v4()
        : text(settings, 'installationId');
    await store.write('notification', 'settings', {
      ...settings,
      'installationId': installation,
    });
    final binding = await api.driverCall(
      origin,
      path: '/pair',
      body: {
        'pairingToken': uri.pathSegments.last,
        'installationId': installation,
        'platform': defaultTargetPlatform == TargetPlatform.iOS
            ? 'ios'
            : 'android',
      },
    );
    if (!RegExp(r'^[a-f0-9]{64}$').hasMatch(text(binding, 'deviceToken')) ||
        text(binding, 'deviceId').isEmpty) {
      throw const AppFailure('El servidor no devolvió una vinculación válida.');
    }
    // Explicit pairing replaces manual links only when no unsent records exist.
    await store.write('driver_binding', 'current', {
      ...binding,
      'origin': origin.toString(),
    });
    for (final s in await sessions()) {
      await store.delete('cache', s.id);
      await store.delete('notification_snapshot', s.id);
    }
    await store.saveSessions([]);
    await synchronizeAssignments();
  }

  @override
  Future<void> synchronizeAssignments() => _assignments ??= _pullAssignments()
      .whenComplete(() => _assignments = null);
  Future<void> _pullAssignments() async {
    final binding = await driverBinding();
    if (binding == null) return;
    final origin = Uri.parse(text(binding, 'origin'));
    final sessionsNow = await sessions();
    var after = 0;
    while (true) {
      final page = await api.driverCall(
        origin,
        path: '/jobs?after=$after',
        credential: text(binding, 'deviceToken'),
      );
      if (text(page, 'deviceId') != text(binding, 'deviceId')) {
        throw const AppFailure(
          'La respuesta no corresponde al conductor vinculado.',
        );
      }
      final rows = (page['jobs'] as List? ?? []).map(jsonObject).toList();
      for (final row in rows) {
        final id = number(row, 'id')?.toInt() ?? 0;
        if (id <= after) {
          throw const AppFailure('La lista de trabajos no es válida.');
        }
        after = id;
        final link = JobLink.parse(
          '$origin/dispatch-driver/${text(row, 'token')}',
        );
        final sessionId = sha256
            .convert(utf8.encode('${link.origin}/${link.token}'))
            .toString();
        final previous = await store.read('assignment_index', id.toString());
        final eventId = text(row, 'eventId').isEmpty
            ? 'assignment-job:$id'
            : 'assignment:${row['eventId']}';
        if (text(row, 'status') == 'Assigned' &&
            (previous == null ||
                previous['deviceId'] != binding['deviceId'] ||
                previous['eventId'] != eventId)) {
          await store.write('assignment_discovery', eventId, {
            'id': eventId,
            'sessionId': sessionId,
            'deviceId': binding['deviceId'],
          });
        }
        await store.write('assignment_index', id.toString(), {
          'sessionId': sessionId,
          'deviceId': binding['deviceId'],
          'eventId': eventId,
        });
        if (!sessionsNow.any((s) => s.id == sessionId)) {
          sessionsNow.add(
            DriverSession(
              id: sessionId,
              link: link,
              label: 'Trabajo asignado #$id',
            ),
          );
        }
      }
      await store.saveSessions(sessionsNow);
      if (page['hasMore'] != true) break;
      if (rows.isEmpty) {
        throw const AppFailure('La paginación de trabajos no es válida.');
      }
    }
  }

  @override
  Future<void> disconnectDriver() async {
    if ((await pending()).isNotEmpty) {
      throw const AppFailure(
        'Sincroniza o resuelve los envíos pendientes antes de desvincular el conductor.',
      );
    }
    final binding = await driverBinding();
    if (binding == null) return;
    try {
      await api.driverCall(
        Uri.parse(text(binding, 'origin')),
        path: '/revoke',
        credential: text(binding, 'deviceToken'),
        body: {},
      );
    } on AppFailure catch (e) {
      if (e.statusCode != 401 && e.statusCode != 403) rethrow;
    }
    for (final s in await sessions()) {
      await store.delete('cache', s.id);
      await store.delete('notification_snapshot', s.id);
    }
    await store.saveSessions([]);
    await store.delete('driver_binding', 'current');
  }

  @override
  Future<List<DriverSession>> sessions() => store.sessions();
  @override
  Future<DriverSession> connect(String value) async {
    final link = JobLink.parse(value, allowLocalHttp: AppConfig.allowLocalHttp);
    final existing = await sessions();
    final id = sha256
        .convert(utf8.encode('${link.origin}/${link.token}'))
        .toString();
    final data = await api.call(link);
    final snapshot = AssignedJob.fromJson(id, data);
    if (snapshot.id <= 0) {
      throw const AppFailure('El enlace no contiene un trabajo válido.');
    }
    final session = DriverSession(id: id, link: link, label: snapshot.title);
    final retained = existing.where((s) => s.id != id).toList();
    if (retained.length >= AppConfig.maxJobs) {
      throw const AppFailure(
        'Puedes conectar hasta 20 trabajos. Desconecta uno antes de agregar otro.',
      );
    }
    await store.write('cache', id, snapshot.toJson());
    await store.saveSessions([...retained, session]);
    return session;
  }

  @override
  Future<void> disconnect(String sessionId) async {
    if ((await pending()).any((p) => p.sessionId == sessionId)) {
      throw const AppFailure(
        'Este trabajo tiene envíos pendientes. Sincronízalos o descártalos antes de desconectarlo.',
      );
    }
    await store.saveSessions(
      (await sessions()).where((s) => s.id != sessionId).toList(),
    );
    await store.delete('cache', sessionId);
  }

  @override
  Future<AssignedJob> load(DriverSession session) async {
    try {
      final snapshot = AssignedJob.fromJson(
        session.id,
        await api.call(session.link),
      );
      await store.write('cache', session.id, snapshot.toJson());
      return snapshot;
    } on AppFailure catch (e) {
      if (!e.retryable) {
        await store.delete('cache', session.id);
        rethrow;
      }
      final cached = await store.read('cache', session.id);
      if (cached == null) rethrow;
      return AssignedJob.fromJson(session.id, cached, cached: true);
    }
  }

  @override
  Future<void> changeStatus(DriverSession session, String status) async {
    // Status timestamps come from the server. Do not fabricate offline start/end times.
    await api.call(session.link, path: '/status', body: {'status': status});
  }

  @override
  Future<void> sendMessage(DriverSession session, String message) async {
    if (message.trim().isEmpty || message.length > 1600) {
      throw const AppFailure('Escribe un mensaje de hasta 1,600 caracteres.');
    }
    await api.call(
      session.link,
      path: '/message',
      body: {'body': message.trim()},
    );
  }

  @override
  Future<Uint8List> photo(DriverSession session, int ticketId) =>
      api.photo(session.link, ticketId);
  @override
  Future<void> queueTicket(DriverSession session, Json payload) async {
    if ((await pending()).where((p) => p.kind == 'ticket').length >= 100) {
      throw const AppFailure(
        'Hay 100 tickets pendientes. Sincroniza antes de agregar más.',
      );
    }
    final id = uuid.v4();
    final metadata = {...payload, 'clientSubmissionId': id};
    final image = metadata.remove('photoBase64');
    // Keep large encrypted images out of the queue index read on every GPS fix.
    if (image != null) {
      await store.write('photo', id, {'photoBase64': image});
      metadata['localPhotoId'] = id;
    }
    final op = PendingOperation(
      id: id,
      sessionId: session.id,
      kind: 'ticket',
      body: metadata,
      createdAt: DateTime.now().toUtc(),
    );
    await store.write('outbox', id, op.toJson());
  }

  @override
  Future<void> queueLocation(DriverSession session, DeviceFix fix) async {
    if (!fix.valid) {
      throw const AppFailure('La ubicación recibida no es válida.');
    }
    if ((await pending()).where((p) => p.kind == 'location').length >= 3000) {
      throw const AppFailure(
        'La cola GPS está llena. Los puntos guardados se conservan. Sincroniza antes de continuar.',
      );
    }
    final id = uuid.v4();
    final op = PendingOperation(
      id: id,
      sessionId: session.id,
      kind: 'location',
      body: fix.toJson(id),
      createdAt: fix.capturedAt.toUtc(),
    );
    await store.write('outbox', id, op.toJson());
  }

  @override
  Future<List<PendingOperation>> pending() async {
    final rows = (await store.list('outbox'))
        .map(PendingOperation.fromJson)
        .toList();
    rows.sort((a, b) => a.createdAt.compareTo(b.createdAt));
    return rows;
  }

  @override
  Future<int> synchronize() =>
      _syncing ??= _flush().whenComplete(() => _syncing = null);
  Future<int> _flush() async {
    final connected = {for (final s in await sessions()) s.id: s};
    var sent = 0;
    final unavailable = <String>{};
    for (final op in (await pending()).where((p) => !p.needsReview).take(150)) {
      if (unavailable.contains(op.sessionId)) continue;
      final session = connected[op.sessionId];
      if (session == null) {
        await store.write(
          'outbox',
          op.id,
          op.reviewed('Reconecta el trabajo antes de reintentar.').toJson(),
        );
        continue;
      }
      try {
        final body = {...op.body};
        final photoId = body.remove('localPhotoId');
        if (photoId != null) {
          final photo = await store.read('photo', photoId as String);
          if (photo == null) {
            throw const AppFailure(
              'No se encuentra la imagen local. Conserva el pendiente y contacta a soporte.',
            );
          }
          body['photoBase64'] = photo['photoBase64'];
        }
        await api.call(
          session.link,
          path: op.kind == 'ticket' ? '/ticket' : '/location',
          body: body,
        );
        // Delete only after an explicit successful server response.
        await store.delete('outbox', op.id);
        await store.delete('photo', op.id);
        sent++;
      } on AppFailure catch (e) {
        if (e.retryable) {
          unavailable.add(op.sessionId);
        } else {
          await store.write('outbox', op.id, op.reviewed(e.message).toJson());
        }
      }
    }
    return sent;
  }

  @override
  Future<void> retry(String id) async {
    final value = await store.read('outbox', id);
    if (value != null) {
      await store.write(
        'outbox',
        id,
        PendingOperation.fromJson(value).retry().toJson(),
      );
    }
  }

  @override
  Future<void> discard(String id) async {
    await store.delete('outbox', id);
    await store.delete('photo', id);
  }
}
