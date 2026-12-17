import 'package:flutter_test/flutter_test.dart';
import 'package:strata_driver/domain/models.dart';
import 'package:strata_driver/data/driver_repository_impl.dart';

import 'repository_test.dart' show FakeApi, MemoryStore;

class MessageApi extends FakeApi {
  final messages = <Json>[];
  @override
  Future<Json> call(JobLink link, {String path = '', Json? body}) async {
    if (path == '/message') {
      messages.add({'sender': 'driver:QA', 'body': body!['body']});
      return {'ok': true};
    }
    return {
      'job': {'id': 7, 'status': 'Accepted'},
      'order': {'id': 1},
      'tickets': <Json>[],
      'messages': List<Json>.from(messages),
    };
  }
}

void main() {
  test('Native receives Dispatch messages and displays driver replies in the same conversation', () async {
    final api = MessageApi();
    final repo = DriverRepositoryImpl(api, MemoryStore());
    final session = await repo.connect(
      'https://dispatch.example.com/dispatch-driver/1234567890abcdef1234567890abcdef',
    );
    api.messages.add({'sender': 'dispatcher', 'body': 'Go to gate B'});
    expect((await repo.load(session)).messages.single['body'], 'Go to gate B');
    await repo.sendMessage(session, 'Received');
    final job = await repo.load(session);
    expect(job.messages.map((m) => m['body']).toList(), [
      'Go to gate B',
      'Received',
    ]);
    expect(job.messages.last['sender'], 'driver:QA');
    api.close();
  });
}
