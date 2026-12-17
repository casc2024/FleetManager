import 'package:flutter/foundation.dart';

import '../../core/app_config.dart';
import '../../domain/driver_repository.dart';
import '../../domain/models.dart';
import '../../domain/ticket_parser.dart';

class TicketViewModel extends ChangeNotifier {
  TicketViewModel(this.repository, this.device, this.session, this.job);
  final DriverRepository repository;
  final DeviceServices device;
  final DriverSession session;
  final AssignedJob job;
  PickedTicketPhoto? photo;
  DeviceFix? location;
  TicketSuggestions? suggestions;
  String? error;
  String? notice;
  bool busy = false, verified = false, saving = false;
  bool _disposed = false;
  int _sequence = 0;
  void _notify() {
    if (!_disposed) notifyListeners();
  }

  Future<void> pick({required bool camera}) async {
    if (busy || saving) return;
    final sequence = ++_sequence;
    busy = true;
    error = null;
    notice = null;
    _notify();
    try {
      final result = await device.pickTicket(
        camera: camera,
        onImageLoaded: (loaded) {
          if (_disposed || sequence != _sequence) return;
          photo = loaded;
          suggestions = TicketParser.parse('');
          verified = false;
          _notify();
        },
      );
      if (_disposed || sequence != _sequence) return;
      if (result == null) {
        notice = camera
            ? 'No photo was confirmed. After taking it, tap ✓ or “Use photo” in the camera.'
            : 'No image was confirmed. Select it and tap “Done” when Android asks.';
        return;
      }
      photo = result;
      suggestions = TicketParser.parse(result.ocrText);
      verified = false;
    } on AppFailure catch (e) {
      error = e.message;
    } catch (_) {
      error =
          'The image could not be read. Check camera and photo permissions.';
    } finally {
      if (!_disposed && sequence == _sequence) {
        busy = false;
        _notify();
      }
    }
  }

  void useRecovered(PickedTicketPhoto recovered) {
    photo = recovered;
    suggestions = TicketParser.parse(recovered.ocrText);
    verified = false;
    _notify();
  }

  void changed() {
    verified = false;
  }

  void confirm(bool value) {
    verified = value;
    _notify();
  }

  Future<void> locate() async {
    if (busy || saving) return;
    busy = true;
    error = null;
    _notify();
    try {
      location = await device.currentLocation();
    } on AppFailure catch (e) {
      error = e.message;
    } catch (_) {
      error = 'The location could not be obtained. You can save the ticket without coordinates.';
    } finally {
      busy = false;
      _notify();
    }
  }

  Future<bool> save({
    required String ticketNumber,
    required String tons,
    String? date,
    String? time,
    String gross = '',
    String tare = '',
  }) async {
    if (saving || busy) return false;
    if (!job.canCapture) {
      error = job.loadsFull
          ? 'All assigned loads already have tickets. Contact Dispatch for an additional load.'
          : 'This job is not available for ticket capture.';
      _notify();
      return false;
    }
    final queued = (await repository.pending())
        .where((op) => op.sessionId == session.id && op.kind == 'ticket')
        .length;
    if (job.assignedLoads != null &&
        job.activeTicketCount + queued >= job.assignedLoads!) {
      error = 'All assigned loads already have tickets or pending submissions. Sync before adding another.';
      _notify();
      return false;
    }
    error = null;
    final value = ticketNumber.trim(),
        net = double.tryParse(tons.trim()),
        g = gross.trim().isEmpty ? null : double.tryParse(gross),
        t = tare.trim().isEmpty ? null : double.tryParse(tare);
    if (!RegExp(r'^[A-Za-z0-9][A-Za-z0-9 ./_\-]{0,39}$').hasMatch(value)) {
      error = 'Enter a valid ticket number up to 40 characters.';
    } else if (net == null || !net.isFinite || net <= 0 || net > 250) {
      error = 'Enter 0.001 to 250 US tons. Use a decimal point.';
    } else if (gross.isNotEmpty || tare.isNotEmpty) {
      if (g == null ||
          t == null ||
          !g.isFinite ||
          !t.isFinite ||
          t < 0 ||
          g <= t ||
          g > 500000) {
        error = 'Enter valid gross and tare in pounds, or leave both empty.';
      } else if (((g - t) / 2000 - net).abs() > .002) {
        error = 'Net must match (gross − tare) / 2,000.';
      }
    }
    if (error == null && photo == null) {
      error = 'Add the original ticket photo.';
    }
    if (error == null && !verified) {
      error = 'Confirm that you verified the information against the image.';
    }
    if (error != null) {
      _notify();
      return false;
    }
    saving = true;
    _notify();
    try {
      final payload = <String, dynamic>{
        'jobId': job.id,
        'ticketNumber': value,
        'netTons': net,
        'grossLb': g,
        'tareLb': t,
        'photoBase64': photo!.base64,
        'photoMime': photo!.mime,
        'extraction': {
          'ocrText': photo!.ocrText,
          'ticketDate': _optional(date),
          'ticketTime': _optional(time),
          'confidence': null,
          'reviewed': true,
          'latitude': location?.latitude,
          'longitude': location?.longitude,
          'locationSource': location == null ? null : 'device',
        },
      };
      await repository.queueTicket(session, payload);
      return true;
    } on AppFailure catch (e) {
      error = e.message;
      return false;
    } catch (_) {
      error =
          'The ticket could not be saved securely. Keep the image and retry.';
      return false;
    } finally {
      saving = false;
      _notify();
    }
  }

  String? _optional(String? value) =>
      value == null || value.trim().isEmpty ? null : value.trim();
  @override
  void dispose() {
    _disposed = true;
    _sequence++;
    super.dispose();
  }
}
