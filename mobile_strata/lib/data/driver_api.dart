import 'dart:async';
import 'dart:convert';
import 'dart:io';
import 'dart:typed_data';

import '../core/app_config.dart';
import '../domain/models.dart';

class DriverApi {
  DriverApi({HttpClient? client}) : _client = client ?? HttpClient() {
    _client.connectionTimeout = const Duration(seconds: 15);
  }
  final HttpClient _client;
  Future<Json> call(JobLink link, {String path = '', Json? body}) =>
      _request(link.endpoint(path), body: body);
  Future<Json> driverCall(
    Uri origin, {
    required String path,
    String? credential,
    Json? body,
  }) => _request(
    origin.resolve('/api/dispatch/workspace/driver-device$path'),
    body: body,
    credential: credential,
  );
  Future<Json> _request(Uri uri, {Json? body, String? credential}) async {
    try {
      final request = await _client
          .openUrl(body == null ? 'GET' : 'POST', uri)
          .timeout(const Duration(seconds: 20));
      request.followRedirects = false;
      request.headers.set(HttpHeaders.acceptHeader, 'application/json');
      request.headers.set(HttpHeaders.cacheControlHeader, 'no-store');
      if (credential != null) {
        request.headers.set(
          HttpHeaders.authorizationHeader,
          'Bearer $credential',
        );
      }
      if (body != null) {
        request.headers.contentType = ContentType.json;
        request.write(jsonEncode(body));
      }
      final response = await request.close().timeout(
        const Duration(seconds: 35),
      );
      final bytes = <int>[];
      await for (final chunk in response.timeout(const Duration(seconds: 35))) {
        if (bytes.length + chunk.length > 16 * 1024 * 1024) {
          throw const AppFailure(
            'The server response exceeds the allowed size.',
          );
        }
        bytes.addAll(chunk);
      }
      Json result;
      try {
        result = jsonObject(jsonDecode(utf8.decode(bytes)));
      } on FormatException {
        if (response.statusCode >= 400) {
          result = {};
        } else {
          throw const AppFailure(
            'The server did not return a valid response.',
            retryable: true,
          );
        }
      }
      if (response.statusCode < 200 ||
          response.statusCode >= 300 ||
          result['ok'] == false) {
        final status = response.statusCode;
        final message = status == 404 || status == 401 || status == 403
            ? credential != null
                  ? 'The phone link is not valid on this server. Check the domain and link your driver again from Dispatch.'
                  : 'This job link is no longer available. Contact dispatch.'
            : text(
                result,
                'mensaje',
                'The request could not be completed ($status).',
              );
        throw AppFailure(
          message,
          retryable: status >= 500 || status == 408 || status == 429,
          statusCode: status,
        );
      }
      return result;
    } on AppFailure {
      rethrow;
    } on TimeoutException {
      throw const AppFailure(
        'The server did not respond. Pending items are still saved.',
        retryable: true,
      );
    } on HandshakeException {
      throw const AppFailure(
        'The secure server connection could not be verified.',
      );
    } on SocketException {
      throw const AppFailure(
        'No connection. Pending items are still saved.',
        retryable: true,
      );
    } on HttpException {
      throw const AppFailure(
        'The connection was interrupted. Retry sync.',
        retryable: true,
      );
    }
  }

  void close() => _client.close();
  Future<Uint8List> photo(JobLink link, int ticketId) async {
    try {
      final request = await _client
          .getUrl(link.endpoint('/photo/$ticketId'))
          .timeout(const Duration(seconds: 20));
      request.followRedirects = false;
      final response = await request.close().timeout(
        const Duration(seconds: 35),
      );
      if (response.statusCode != 200 ||
          ![
            'image/jpeg',
            'image/png',
            'image/webp',
          ].contains(response.headers.contentType?.mimeType)) {
        throw const AppFailure('The original image is not available.');
      }
      final bytes = <int>[];
      await for (final chunk in response.timeout(const Duration(seconds: 35))) {
        if (bytes.length + chunk.length > AppConfig.maxPhotoBytes) {
          throw const AppFailure('The image exceeds 8 MB.');
        }
        bytes.addAll(chunk);
      }
      return Uint8List.fromList(bytes);
    } on AppFailure {
      rethrow;
    } catch (_) {
      throw const AppFailure(
        'The image could not be downloaded. Check your connection.',
        retryable: true,
      );
    }
  }
}
