import 'dart:async';

import 'package:firebase_core/firebase_core.dart';
import 'package:firebase_messaging/firebase_messaging.dart';
import 'package:flutter/foundation.dart';
import 'package:flutter_local_notifications/flutter_local_notifications.dart';

import '../core/app_config.dart';

/// APNs registration is asynchronous after the iOS permission dialog closes.
Future<bool> waitForApplePushRegistration(
  Future<String?> Function() readToken, {
  int attempts = 20,
  Future<void> Function(Duration)? pause,
}) async {
  for (var i = 0; i < attempts; i++) {
    final token = await readToken();
    if (token != null && token.isNotEmpty) return true;
    if (i + 1 < attempts) {
      await (pause ?? Future<void>.delayed)(const Duration(milliseconds: 500));
    }
  }
  return false;
}

class PushConfig {
  static const project = String.fromEnvironment('FIREBASE_PROJECT_ID');
  static const appId = String.fromEnvironment('FIREBASE_APP_ID');
  static const apiKey = String.fromEnvironment('FIREBASE_API_KEY');
  static const sender = String.fromEnvironment('FIREBASE_MESSAGING_SENDER_ID');
  static const iosBundle = String.fromEnvironment('FIREBASE_IOS_BUNDLE_ID');
  static bool get configured =>
      [project, appId, apiKey, sender].every((s) => s.isNotEmpty);
  static FirebaseOptions get options => FirebaseOptions(
    apiKey: apiKey,
    appId: appId,
    messagingSenderId: sender,
    projectId: project,
    iosBundleId: iosBundle.isEmpty ? null : iosBundle,
  );
}

@pragma('vm:entry-point')
Future<void> strataBackgroundMessage(RemoteMessage message) async {
  // Notification payloads are displayed by Android/APNs. Never send a second
  // local notification here, or access job tokens from this background isolate.
  if (PushConfig.configured) {
    await Firebase.initializeApp(options: PushConfig.options);
  }
}

abstract interface class NotificationService {
  bool get pushConfigured;
  Future<void> initialize({
    required void Function(String) onTap,
    required void Function(Map<String, dynamic>) onPush,
    required void Function() onTokenChanged,
  });
  Future<bool> requestPermission();
  Future<String?> token();
  Future<void> disablePush();
  Future<void> show(int id, String payload);
  Future<void> cancelAll();
  void dispose();
}

class NativeNotificationService implements NotificationService {
  final _local = FlutterLocalNotificationsPlugin();
  final _listeners = <StreamSubscription<dynamic>>[];
  bool _firebaseReady = false;
  String? _registration;
  @override
  bool get pushConfigured => PushConfig.configured;
  @override
  Future<void> initialize({
    required void Function(String) onTap,
    required void Function(Map<String, dynamic>) onPush,
    required void Function() onTokenChanged,
  }) async {
    await _local.initialize(
      settings: const InitializationSettings(
        android: AndroidInitializationSettings('ic_strata_notification'),
        iOS: DarwinInitializationSettings(
          requestAlertPermission: false,
          requestBadgePermission: false,
          requestSoundPermission: false,
        ),
      ),
      onDidReceiveNotificationResponse: (r) {
        if (r.payload != null) onTap(r.payload!);
      },
    );
    await _local
        .resolvePlatformSpecificImplementation<
          AndroidFlutterLocalNotificationsPlugin
        >()
        ?.createNotificationChannel(
          const AndroidNotificationChannel(
            'strata_dispatch',
            'TERVOX Dispatch',
            description: 'Job updates, messages and tickets',
            importance: Importance.high,
          ),
        );
    final launch = await _local.getNotificationAppLaunchDetails();
    if (launch?.didNotificationLaunchApp == true) {
      onTap(launch!.notificationResponse?.payload ?? '');
    }
    if (!pushConfigured) return;
    await Firebase.initializeApp(options: PushConfig.options);
    _firebaseReady = true;
    FirebaseMessaging.onBackgroundMessage(strataBackgroundMessage);
    await FirebaseMessaging.instance.setAutoInitEnabled(false);
    // One display path: OS while backgrounded, local plugin while foregrounded.
    await FirebaseMessaging.instance
        .setForegroundNotificationPresentationOptions(
          alert: false,
          badge: false,
          sound: false,
        );
    _listeners.add(FirebaseMessaging.onMessage.listen((m) => onPush(m.data)));
    _listeners.add(
      FirebaseMessaging.onMessageOpenedApp.listen((m) {
        onPush({...m.data, 'opened': true});
        if (m.data['type'] != 'job_assigned') {
          onTap(m.data['sessionId']?.toString() ?? '');
        }
      }),
    );
    _listeners.add(
      FirebaseMessaging.instance.onRegistered.listen((id) {
        _registration = id;
        onTokenChanged();
      }),
    );
    final initial = await FirebaseMessaging.instance.getInitialMessage();
    if (initial != null) {
      onPush({...initial.data, 'opened': true});
      if (initial.data['type'] != 'job_assigned') {
        onTap(initial.data['sessionId']?.toString() ?? '');
      }
    }
  }

  @override
  Future<bool> requestPermission() async {
    if (_firebaseReady) {
      final p = await FirebaseMessaging.instance.requestPermission();
      return p.authorizationStatus == AuthorizationStatus.authorized ||
          p.authorizationStatus == AuthorizationStatus.provisional;
    }
    if (defaultTargetPlatform == TargetPlatform.android) {
      return await _local
              .resolvePlatformSpecificImplementation<
                AndroidFlutterLocalNotificationsPlugin
              >()
              ?.requestNotificationsPermission() ??
          false;
    }
    return await _local
            .resolvePlatformSpecificImplementation<
              IOSFlutterLocalNotificationsPlugin
            >()
            ?.requestPermissions(alert: true, badge: true, sound: true) ??
        false;
  }

  @override
  Future<String?> token() async {
    if (!_firebaseReady) return null;
    if (defaultTargetPlatform == TargetPlatform.iOS &&
        !await waitForApplePushRegistration(
          FirebaseMessaging.instance.getAPNSToken,
        )) {
      throw const AppFailure(
        'iOS has not confirmed APNs registration yet. Check the connection and retry push registration. If it persists, verify the Apple signing and the Push Notifications capability.',
      );
    }
    await FirebaseMessaging.instance.setAutoInitEnabled(true);
    if (_registration != null) return _registration;
    final registration = Completer<String>();
    final listener = FirebaseMessaging.instance.onRegistered.listen((id) {
      if (!registration.isCompleted) registration.complete(id);
    });
    try {
      await FirebaseMessaging.instance.register().timeout(
        const Duration(seconds: 25),
      );
      return _registration = await registration.future.timeout(
        const Duration(seconds: 25),
      );
    } finally {
      await listener.cancel();
    }
  }

  @override
  Future<void> disablePush() async {
    if (!_firebaseReady) return;
    await FirebaseMessaging.instance.setAutoInitEnabled(false);
    await FirebaseMessaging.instance.unregister();
    _registration = null;
  }

  @override
  Future<void> show(int id, String payload) => _local.show(
    id: id,
    title: 'TERVOX Driver',
    body: 'You have a new Dispatch update. Open the app to review it.',
    payload: payload,
    notificationDetails: const NotificationDetails(
      android: AndroidNotificationDetails(
        'strata_dispatch',
        'TERVOX Dispatch',
        importance: Importance.high,
        priority: Priority.high,
        visibility: NotificationVisibility.private,
        icon: 'ic_strata_notification',
      ),
      iOS: DarwinNotificationDetails(
        presentAlert: true,
        presentSound: true,
        presentBanner: true,
        presentList: true,
      ),
    ),
  );
  @override
  Future<void> cancelAll() => _local.cancelAll();
  @override
  void dispose() {
    for (final s in _listeners) {
      unawaited(s.cancel());
    }
  }
}
