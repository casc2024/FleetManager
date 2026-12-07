import 'dart:convert';
import 'dart:typed_data';

import 'package:crypto/crypto.dart';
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
