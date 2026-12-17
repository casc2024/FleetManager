import 'dart:convert';
import 'dart:typed_data';

import '../core/app_config.dart';

typedef Json = Map<String, dynamic>;
Json jsonObject(dynamic value) =>
    value is Map ? Map<String, dynamic>.from(value) : <String, dynamic>{};
String text(Json data, String key, [String fallback = '']) =>
    data[key]?.toString() ?? fallback;
double? number(Json data, String key) => data[key] is num
    ? (data[key] as num).toDouble()
    : double.tryParse(text(data, key));

class JobLink {
  const JobLink({required this.origin, required this.token});
  final Uri origin;
  final String token;
  factory JobLink.parse(String input, {bool allowLocalHttp = false}) {
    final uri = Uri.tryParse(input.trim());
    final local =
        uri != null &&
        const ['localhost', '127.0.0.1', '10.0.2.2', '::1'].contains(uri.host);
    if (uri == null ||
        !uri.hasAuthority ||
        uri.host.isEmpty ||
        uri.userInfo.isNotEmpty ||
        uri.hasQuery ||
        uri.hasFragment ||
        !(uri.scheme == 'https' ||
            (allowLocalHttp && local && uri.scheme == 'http')) ||
        !RegExp(r'^/dispatch-driver/[a-fA-F0-9]{32,64}$').hasMatch(uri.path)) {
      throw const AppFailure('Paste the HTTPS job link sent by dispatch.');
    }
    return JobLink(
      origin: uri.replace(path: '', query: null, fragment: null),
      token: uri.pathSegments.last,
    );
  }
  Uri endpoint([String suffix = '']) =>
      origin.replace(path: '/api/dispatch/workspace/mobile/$token$suffix');
  Json toJson() => {'origin': origin.toString(), 'token': token};
  factory JobLink.fromJson(Json data) => JobLink.parse(
    '${data['origin']}/dispatch-driver/${data['token']}',
    allowLocalHttp: AppConfig.allowLocalHttp,
  );
  @override
  String toString() => 'JobLink(${origin.host}, [redacted])';
}

class DriverSession {
  const DriverSession({
    required this.id,
    required this.link,
    required this.label,
  });
  final String id;
  final JobLink link;
  final String label;
  Json toJson() => {'id': id, 'link': link.toJson(), 'label': label};
  factory DriverSession.fromJson(Json data) => DriverSession(
    id: text(data, 'id'),
    link: JobLink.fromJson(jsonObject(data['link'])),
    label: text(data, 'label'),
  );
}

class AssignedJob {
  const AssignedJob({
    required this.sessionId,
    required this.job,
    required this.order,
    required this.tickets,
    required this.messages,
    required this.fetchedAt,
    this.cached = false,
  });
  final String sessionId;
  final Json job;
  final Json order;
  final List<Json> tickets;
  final List<Json> messages;
  final DateTime fetchedAt;
  final bool cached;
  int get id => (job['id'] as num).toInt();
  String get status => text(job, 'status');
  String get title => text(order, 'name', 'Trabajo asignado');
  String get driver => text(job, 'driverName');
  String get serviceDate => text(order, 'serviceDate').split('T').first;
  bool isOnServiceDay(DateTime day) =>
      serviceDate ==
      '${day.year.toString().padLeft(4, '0')}-${day.month.toString().padLeft(2, '0')}-${day.day.toString().padLeft(2, '0')}';
  String get orderNumber => text(order, 'orderNo');
  bool isBeforeServiceDay(DateTime day) {
    final parsed = DateTime.tryParse(serviceDate);
    return parsed != null &&
        parsed.isBefore(DateTime(day.year, day.month, day.day));
  }

  double? get assignedLoads =>
      number(job, 'plannedLoads') ?? number(job, 'requestedLoads');
  int get activeTicketCount =>
      tickets.where((ticket) => text(ticket, 'status') != 'Voided').length;
  bool get loadsFull =>
      assignedLoads != null && activeTicketCount >= assignedLoads!;
  bool get executionActive =>
      ['In progress', 'In Transit', 'Completed'].contains(status) &&
      text(order, 'status') != 'Cancelled';
  bool get canCapture => executionActive && !loadsFull;
  Json toJson() => {
    'sessionId': sessionId,
    'job': job,
    'order': order,
    'tickets': tickets,
    'messages': messages,
    'fetchedAt': fetchedAt.toUtc().toIso8601String(),
  };
  factory AssignedJob.fromJson(
    String sessionId,
    Json data, {
    bool cached = false,
    DateTime? fetchedAt,
  }) => AssignedJob(
    sessionId: sessionId,
    job: jsonObject(data['job']),
    order: jsonObject(data['order']),
    tickets: (data['tickets'] as List? ?? []).map(jsonObject).toList(),
    messages: (data['messages'] as List? ?? []).map(jsonObject).toList(),
    fetchedAt:
        fetchedAt ??
        DateTime.tryParse(text(data, 'fetchedAt')) ??
        DateTime.now().toUtc(),
    cached: cached,
  );
}

class PendingOperation {
  const PendingOperation({
    required this.id,
    required this.sessionId,
    required this.kind,
    required this.body,
    required this.createdAt,
    this.needsReview = false,
    this.error,
  });
  final String id;
  final String sessionId;
  final String kind;
  final Json body;
  final DateTime createdAt;
  final bool needsReview;
  final String? error;
  Json toJson() => {
    'id': id,
    'sessionId': sessionId,
    'kind': kind,
    'body': body,
    'createdAt': createdAt.toUtc().toIso8601String(),
    'needsReview': needsReview,
    'error': error,
  };
  factory PendingOperation.fromJson(Json data) => PendingOperation(
    id: text(data, 'id'),
    sessionId: text(data, 'sessionId'),
    kind: text(data, 'kind'),
    body: jsonObject(data['body']),
    createdAt: DateTime.parse(text(data, 'createdAt')),
    needsReview: data['needsReview'] == true,
    error: data['error'] as String?,
  );
  PendingOperation reviewed(String message) => PendingOperation(
    id: id,
    sessionId: sessionId,
    kind: kind,
    body: body,
    createdAt: createdAt,
    needsReview: true,
    error: message,
  );
  PendingOperation retry() => PendingOperation(
    id: id,
    sessionId: sessionId,
    kind: kind,
    body: body,
    createdAt: createdAt,
  );
}

class PickedTicketPhoto {
  const PickedTicketPhoto({
    required this.bytes,
    required this.mime,
    required this.ocrText,
    this.ocrError,
  });
  final Uint8List bytes;
  final String mime;
  final String ocrText;
  final String? ocrError;
  String get base64 => base64Encode(bytes);
}

class DeviceFix {
  const DeviceFix({
    required this.latitude,
    required this.longitude,
    required this.accuracy,
    required this.capturedAt,
    this.speed,
  });
  final double latitude;
  final double longitude;
  final double accuracy;
  final DateTime capturedAt;
  final double? speed;
  bool get valid =>
      latitude.isFinite &&
      longitude.isFinite &&
      accuracy.isFinite &&
      latitude.abs() <= 90 &&
      longitude.abs() <= 180 &&
      accuracy >= 0 &&
      accuracy <= 500;
  Json toJson(String sampleId) => {
    'latitude': latitude,
    'longitude': longitude,
    'accuracy': accuracy,
    'capturedAt': capturedAt.toUtc().toIso8601String(),
    'sampleId': sampleId,
    if (speed != null && speed! >= 0) 'speedMps': speed,
  };
}

String serviceDateLabel(String value) {
  final day = value.split('T').first;
  if (!RegExp(r'^\d{4}-\d{2}-\d{2}$').hasMatch(day)) return 'Date not set';
  return '${day.substring(5, 7)}/${day.substring(8, 10)}/${day.substring(0, 4)}';
}
