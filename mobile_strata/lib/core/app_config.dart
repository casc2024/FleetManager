import 'package:flutter/foundation.dart';

abstract final class AppConfig {
  static const appName = 'TERVOX Driver';
  static const allowLocalHttp =
      kDebugMode &&
      bool.fromEnvironment('ALLOW_INSECURE_LOCALHOST', defaultValue: false);
  static const maxPhotoBytes = 8 * 1024 * 1024;
  static const maxJobs = 20;
}

class AppFailure implements Exception {
  const AppFailure(this.message, {this.retryable = false, this.statusCode});
  final String message;
  final bool retryable;
  final int? statusCode;
  @override
  String toString() => message;
}
