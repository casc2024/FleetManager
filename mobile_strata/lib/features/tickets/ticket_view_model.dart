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
            ? 'No se confirmó una foto. Después de tomarla, pulsa ✓ o «Usar foto» en la cámara.'
            : 'No se confirmó una imagen. Selecciónala y pulsa «Listo» o «Done» cuando Android lo solicite.';
        return;
      }
      photo = result;
      suggestions = TicketParser.parse(result.ocrText);
      verified = false;
    } on AppFailure catch (e) {
      error = e.message;
    } catch (_) {
      error = 'No se pudo leer la imagen. Revisa los permisos de cámara y fotografías.';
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
      error = 'No se pudo obtener la ubicación. Puedes guardar el ticket sin coordenadas.';
    } finally {
      busy = false;
      _notify();
    }
  }

  Future<bool> save({
    required String ticketNumber,
    required String tons,
    String? material,
    String? date,
    String? time,
    String gross = '',
    String tare = '',
  }) async {
    if (saving || busy) return false;
    error = null;
    final value = ticketNumber.trim(),
        net = double.tryParse(tons.trim()),
        g = gross.trim().isEmpty ? null : double.tryParse(gross),
        t = tare.trim().isEmpty ? null : double.tryParse(tare);
    if (!RegExp(r'^[A-Za-z0-9][A-Za-z0-9 ./_\-]{0,39}$').hasMatch(value)) {
      error = 'Ingresa un número de ticket válido de hasta 40 caracteres.';
    } else if (net == null || !net.isFinite || net <= 0 || net > 250) {
      error = 'Ingresa de 0.001 a 250 toneladas US. Utiliza punto decimal.';
    } else if (gross.isNotEmpty || tare.isNotEmpty) {
      if (g == null ||
          t == null ||
          !g.isFinite ||
          !t.isFinite ||
          t < 0 ||
          g <= t ||
          g > 500000) {
        error = 'Ingresa bruto y tara válidos en libras, o deja ambos vacíos.';
      } else if (((g - t) / 2000 - net).abs() > .002) {
        error = 'El neto debe coincidir con (bruto − tara) / 2,000.';
      }
    }
    if (error == null && photo == null) {
      error = 'Agrega la foto original del ticket.';
    }
    if (error == null && !verified) {
      error = 'Confirma que verificaste la información con la imagen.';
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
          'material': _optional(material),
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
      error = 'No se pudo guardar el ticket de forma segura. Conserva la imagen y reintenta.';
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
