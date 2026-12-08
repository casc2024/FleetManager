import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:strata_driver/core/app_config.dart';
import 'package:strata_driver/data/driver_api.dart';
import 'package:strata_driver/data/driver_repository_impl.dart';
import 'package:strata_driver/data/encrypted_store.dart';
import 'package:strata_driver/domain/models.dart';

class MemoryStore implements LocalStore {
  List<DriverSession> links = [];
  final rows = <String, Json>{};
  @override
  Future<List<DriverSession>> sessions() async => links;
  @override
  Future<void> saveSessions(List<DriverSession> values) async {
    links = values;
  }

  @override
  Future<Json?> read(String kind, String id) async => rows['$kind:$id'];
  @override
  Future<List<Json>> list(String kind) async => rows.entries
      .where((e) => e.key.startsWith('$kind:'))
      .map((e) => e.value)
      .toList();
  @override
  Future<void> write(String kind, String id, Json value) async {
    rows['$kind:$id'] = value;
  }

  @override
  Future<void> delete(String kind, String id) async {
    rows.remove('$kind:$id');
  }
}

class FakeApi extends DriverApi {
  AppFailure? failure;
  final calls = <Json>[];
  final driverCalls = <Json>[];
  @override
  Future<Json> driverCall(
    Uri origin, {
    required String path,
    String? credential,
    Json? body,
  }) async {
    driverCalls.add({'path': path, 'credential': credential, 'body': body});
    if (body != null) calls.add({...body});
    if (failure != null) throw failure!;
    return {};
  }

  @override
  Future<Json> call(JobLink link, {String path = '', Json? body}) async {
    if (body != null) calls.add({...body});
    if (failure != null) throw failure!;
    return {
      'job': {'id': 7, 'status': 'Accepted'},
      'order': {'name': 'Test job'},
      'tickets': <Json>[],
      'messages': <Json>[],
    };
  }

  @override
  Future<Uint8List> photo(JobLink link, int id) async => Uint8List(0);
}

void main() {
  late MemoryStore store;
  late FakeApi api;
  late DriverRepositoryImpl repository;
  late DriverSession session;
  setUp(() async {
    store = MemoryStore();
    api = FakeApi();
    repository = DriverRepositoryImpl(api, store);
    session = await repository.connect(
      'https://dispatch.example.com/dispatch-driver/1234567890abcdef1234567890abcdef',
    );
  });
  tearDown(() => api.close());
  test(
    'Transient failures keep ticket payload and submission ID across retries',
    () async {
      await repository.queueTicket(session, {
        'ticketNumber': 'BOL-42',
        'netTons': 27.4,
      });
      api.failure = const AppFailure('offline', retryable: true);
      expect(await repository.synchronize(), 0);
      expect((await repository.pending()).single.needsReview, isFalse);
      final key = api.calls.single['clientSubmissionId'];
      api.failure = null;
      expect(await repository.synchronize(), 1);
      expect(api.calls.last['clientSubmissionId'], key);
      expect(await repository.pending(), isEmpty);
    },
  );
  test(
    'Permanent rejections remain visible until explicit retry or discard',
    () async {
      await repository.queueTicket(session, {'ticketNumber': '42'});
      api.failure = const AppFailure('Job cancelled');
      await repository.synchronize();
      final rejected = (await repository.pending()).single;
      expect(rejected.needsReview, isTrue);
      await repository.synchronize();
      expect(api.calls.length, 1);
      expect(
        () => repository.disconnect(session.id),
        throwsA(isA<AppFailure>()),
      );
      await repository.retry(rejected.id);
      api.failure = null;
      expect(await repository.synchronize(), 1);
    },
  );
  test(
    'Cached job survives network outage but is removed after revoked link',
    () async {
      api.failure = const AppFailure('offline', retryable: true);
      expect((await repository.load(session)).cached, isTrue);
      api.failure = const AppFailure('not authorized');
      await expectLater(repository.load(session), throwsA(isA<AppFailure>()));
      expect(await store.read('cache', session.id), isNull);
    },
  );
}
