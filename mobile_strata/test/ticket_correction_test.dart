import 'package:flutter_test/flutter_test.dart';
import 'package:strata_driver/core/app_config.dart';
import 'package:strata_driver/data/driver_repository_impl.dart';
import 'package:strata_driver/domain/models.dart';

import 'repository_test.dart' show FakeApi, MemoryStore;

class CorrectionApi extends FakeApi {
  String? pathUsed;
  Json? bodyUsed;
  @override
  Future<Json> call(JobLink link, {String path = '', Json? body}) async {
    pathUsed = path;
    bodyUsed = body;
    return super.call(link, path: path, body: body);
  }
}

void main() {
  test('Void uses the ticket revision online and never deletes the local original on failure', () async {
    final api = CorrectionApi(),
        store = MemoryStore(),
        repo = DriverRepositoryImpl(api, store);
    final session = DriverSession(
      id: 'fixture',
      link: JobLink(
        origin: Uri.parse('https://dispatch.example.com'),
        token: '1234567890abcdef1234567890abcdef',
      ),
      label: 'Driver',
    );
    await store.write('cache', session.id, {
      'tickets': [
        {'id': 42, 'status': 'Approved', 'hasPhoto': true},
      ],
    });
    await repo.voidTicket(session, 42, 7);
    expect(api.pathUsed, '/ticket/42/void');
    expect(api.bodyUsed, {'revision': 7});
    expect(await repo.pending(), isEmpty);
    api.failure = const AppFailure('Offline', retryable: true);
    await expectLater(
      repo.voidTicket(session, 42, 7),
      throwsA(isA<AppFailure>()),
    );
    expect(
      (await store.read('cache', session.id))!['tickets'][0]['status'],
      'Approved',
    );
    expect(await repo.pending(), isEmpty);
    api.close();
  });
}
