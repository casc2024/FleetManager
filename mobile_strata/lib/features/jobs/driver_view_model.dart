import 'dart:async';

import 'package:flutter/foundation.dart';

import '../../core/app_config.dart';
import '../../domain/driver_repository.dart';
import '../../domain/models.dart';

class DriverViewModel extends ChangeNotifier {
  DriverViewModel(this.repository, this.device);
  final DriverRepository repository;
  final DeviceServices device;
  List<DriverSession> sessions = [];
  List<AssignedJob> jobs = [];
  List<PendingOperation> pending = [];
  String? selectedId;
  String? error;
  String? notice;
  bool busy = false, syncing = false, initialized = false;
  bool _disposed = false;
  Timer? _timer;
  StreamSubscription<DeviceFix>? _tracking;
  String? trackingSession;
  DateTime? lastFix;
  AssignedJob? get selected {
    for (final job in jobs) {
      if (job.sessionId == selectedId) return job;
    }
    return jobs.isEmpty ? null : jobs.first;
  }

  DriverSession session(String id) => sessions.firstWhere((s) => s.id == id);
  void _notify() {
    if (!_disposed) notifyListeners();
  }

  Future<void> initialize() async {
    await refresh();
    initialized = true;
    _timer = Timer.periodic(
      const Duration(seconds: 30),
      (_) => synchronize(quiet: true),
    );
    _notify();
  }

  Future<void> refresh() async {
    if (busy) return;
    busy = true;
    error = null;
    _notify();
    try {
      sessions = await repository.sessions();
      final loaded = <AssignedJob>[];
      final failures = <String>[];
      for (final s in sessions) {
        try {
          loaded.add(await repository.load(s));
        } on AppFailure catch (e) {
          failures.add('${s.label}: ${e.message}');
        }
      }
      jobs = loaded;
      selectedId ??= jobs.isEmpty ? null : jobs.first.sessionId;
      error = failures.isEmpty ? null : failures.join('\n');
      pending = await repository.pending();
    } catch (_) {
      error = 'No se pudieron leer los datos locales de forma segura. Reintenta sin desinstalar la aplicación.';
    } finally {
      busy = false;
      _notify();
    }
  }

  Future<bool> connect(String link) async {
    if (busy) return false;
    busy = true;
    error = null;
    _notify();
    try {
      final s = await repository.connect(link);
      selectedId = s.id;
      sessions = await repository.sessions();
      jobs = [
        ...jobs.where((j) => j.sessionId != s.id),
        await repository.load(s),
      ];
      notice = 'Trabajo conectado.';
      return true;
    } on AppFailure catch (e) {
      error = e.message;
      return false;
    } catch (_) {
      error = 'No se pudo conectar el trabajo de forma segura.';
      return false;
    } finally {
      busy = false;
      _notify();
    }
  }

  void select(String id) {
    selectedId = id;
    _notify();
  }

  Future<void> transition(AssignedJob job) async {
    final next = {
      'Assigned': 'Accepted',
      'Accepted': 'In progress',
      'In progress': 'Completed',
    }[job.status];
    if (next == null || busy) return;
    busy = true;
    error = null;
    _notify();
    var changed = false;
    try {
      await repository.changeStatus(session(job.sessionId), next);
      changed = true;
    } on AppFailure catch (e) {
      error = e.message;
    } catch (_) {
      error = 'No se pudo cambiar el estado. Actualiza antes de reintentar.';
    } finally {
      busy = false;
    }
    if (changed) {
      if (next == 'Completed') await stopTracking();
      await refresh();
    } else {
      _notify();
    }
  }

  Future<void> synchronize({bool quiet = false}) async {
    if (syncing || !initialized) return;
    syncing = true;
    if (!quiet) error = null;
    _notify();
    try {
      final sent = await repository.synchronize();
      pending = await repository.pending();
      if (!quiet) {
        notice = sent > 0 ? '$sent envíos confirmados por el servidor.' : 'No hay nuevos envíos confirmados. Revisa la conexión y los pendientes.';
      }
      if (sent > 0 && !busy) await refresh();
    } catch (_) {
      if (!quiet) {
        error = 'No se pudo sincronizar. Los pendientes se conservan.';
      }
    } finally {
      syncing = false;
      _notify();
    }
  }

  Future<void> updateQueue() async {
    pending = await repository.pending();
    _notify();
  }

  Future<void> retry(String id) async {
    await repository.retry(id);
    await updateQueue();
    await synchronize();
  }

  Future<void> discard(String id) async {
    await repository.discard(id);
    await updateQueue();
  }

  Future<void> disconnect(String id) async {
    if (trackingSession == id) await stopTracking();
    try {
      await repository.disconnect(id);
      jobs.removeWhere((j) => j.sessionId == id);
      sessions = await repository.sessions();
      if (selectedId == id) selectedId = null;
      _notify();
    } on AppFailure catch (e) {
      error = e.message;
      _notify();
    }
  }

  Future<void> startTracking(AssignedJob job) async {
    await stopTracking();
    error = null;
    trackingSession = job.sessionId;
    _notify();
    _tracking = device.locations().listen(
      (fix) async {
        if (_disposed ||
            trackingSession != job.sessionId ||
            lastFix != null &&
                fix.capturedAt.difference(lastFix!).inSeconds < 15) {
          return;
        }
        try {
          await repository.queueLocation(session(job.sessionId), fix);
          lastFix = fix.capturedAt;
          await updateQueue();
        } catch (_) {
          error = 'No se pudo guardar el punto GPS. Se detuvo el seguimiento y se conservan los pendientes.';
          await stopTracking();
        }
      },
      onError: (Object e) async {
        error = e is AppFailure
            ? e.message
            : 'El seguimiento GPS se interrumpió.';
        await stopTracking();
      },
    );
  }

  Future<void> stopTracking() async {
    await _tracking?.cancel();
    _tracking = null;
    trackingSession = null;
    lastFix = null;
    _notify();
  }

  @override
  void dispose() {
    _disposed = true;
    _timer?.cancel();
    unawaited(_tracking?.cancel());
    super.dispose();
  }
}
