import 'dart:async';

import 'package:flutter/foundation.dart';

import '../../core/app_config.dart';
import '../../domain/driver_repository.dart';
import '../../domain/models.dart';
import '../notifications/driver_notifications.dart';

class DriverViewModel extends ChangeNotifier {
  DriverViewModel(this.repository, this.device, {this.notifications}) {
    notifications?.addListener(_notify);
    notifications?.pullAssignments = repository.synchronizeAssignments;
    notifications?.onAssignmentsReceived = () {
      if (!_disposed) unawaited(refresh());
    };
  }
  final DriverNotifications? notifications;
  final DriverRepository repository;
  final DeviceServices device;
  Json? driver;
  bool driverVerified = false;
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
    await notifications?.initialize();
    await refresh();
    initialized = true;
    _timer = Timer.periodic(
      const Duration(seconds: 10),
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
      driver = await repository.driverBinding();
      driverVerified = false;
      String? assignmentError;
      try {
        await repository.synchronizeAssignments();
        driverVerified = driver != null;
      } on AppFailure catch (e) {
        assignmentError = e.message;
      }
      sessions = await repository.sessions();
      final loaded = <AssignedJob>[];
      final failures = <String>[];
      if (assignmentError != null) failures.add(assignmentError);
      for (final s in sessions) {
        try {
          loaded.add(await repository.load(s));
        } on AppFailure catch (e) {
          if (e.statusCode != 410) failures.add('${s.label}: ${e.message}');
        }
      }
      jobs = loaded;
      if (!jobs.any((j) => j.sessionId == selectedId)) {
        selectedId = jobs.isEmpty ? null : jobs.first.sessionId;
      }
      if (trackingSession != null &&
          !jobs.any(
            (j) =>
                j.sessionId == trackingSession &&
                ['In progress', 'In Transit'].contains(j.status),
          )) {
        await stopTracking();
      }
      error = failures.isEmpty ? null : failures.join('\n');
      pending = await repository.pending();
      await notifications?.observe(jobs);
    } catch (_) {
      error = 'Local data could not be read securely. Retry without uninstalling the app.';
    } finally {
      busy = false;
      _notify();
    }
  }

  Future<bool> connect(String link) async {
    if (link.contains('/dispatch-driver-connect/')) return pairDriver(link);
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
      await notifications?.observe(jobs);
      if (notifications != null) unawaited(notifications!.register());
      return true;
    } on AppFailure catch (e) {
      error = e.message;
      return false;
    } catch (_) {
      error = 'The job could not be connected securely.';
      return false;
    } finally {
      busy = false;
      _notify();
    }
  }

  Future<bool> pairDriver(String link) async {
    if (busy) return false;
    busy = true;
    error = null;
    _notify();
    var saved = false;
    try {
      await repository.pairDriver(link);
      saved = true;
    } on AppFailure catch (e) {
      error = e.message;
    } catch (_) {
      error = 'The driver could not be linked. Request a new link if the previous one was already used.';
    } finally {
      driver = await repository.driverBinding();
      busy = false;
    }
    if (driver != null) {
      await notifications?.clearInbox();
      await refresh();
      if (notifications != null) unawaited(notifications!.register());
    }
    _notify();
    return saved;
  }

  Future<void> unpairDriver() async {
    try {
      await stopTracking();
      await repository.disconnectDriver();
      await notifications?.clearInbox();
      driver = null;
      sessions = [];
      jobs = [];
      await refresh();
    } on AppFailure catch (e) {
      error = e.message;
      _notify();
    }
  }

  void select(String id) {
    selectedId = id;
    _notify();
  }

  Future<void> transition(AssignedJob job, {String? target}) async {
    final next =
        target ??
        {
          'Sent': 'Accepted',
          'Accepted': 'In progress',
          'In progress': 'Completed',
          'Paused': 'In progress',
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
      error = 'The status could not be changed. Refresh before retrying.';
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
        notice = sent > 0 ? '$sent submissions confirmed by the server.' : 'No new submissions confirmed. Check the connection and pending items.';
      }
      if (!busy) await refresh();
    } catch (_) {
      if (!quiet) {
        error = 'Sync failed. Pending items are kept.';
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
      if ((await repository.pending()).any((p) => p.sessionId == id)) {
        throw const AppFailure(
          'This job has pending submissions. Sync or discard them before disconnecting.',
        );
      }
      if (notifications?.enabled == true &&
          notifications!.service.pushConfigured) {
        await notifications!.unregister(session(id));
      }
      await repository.disconnect(id);
      await notifications?.forget(id);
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
          error = 'The GPS point could not be saved. Tracking stopped and pending items are kept.';
          await stopTracking();
        }
      },
      onError: (Object e) async {
        error = e is AppFailure ? e.message : 'GPS tracking was interrupted.';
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
    notifications?.removeListener(_notify);
    notifications?.dispose();
    unawaited(_tracking?.cancel());
    super.dispose();
  }
}
