import 'package:flutter_test/flutter_test.dart';
import 'package:strata_driver/domain/models.dart';

void main() {
  AssignedJob job(String date) => AssignedJob(
    sessionId: 'x',
    job: {'id': 1},
    order: {'serviceDate': date},
    tickets: [],
    messages: [],
    fetchedAt: DateTime.now(),
  );
  test(
    'Jobs use service dates rather than ticket or assignment creation dates',
    () {
      final today = DateTime(2026, 12, 16);
      expect(job('2026-12-16').isOnServiceDay(today), isTrue);
      expect(job('2026-12-15').isOnServiceDay(today), isFalse);
      expect(job('2026-12-17').isOnServiceDay(today), isFalse);
      expect(job('').isOnServiceDay(today), isFalse);
      expect(job('2026-12-15').isBeforeServiceDay(today), isTrue);
      expect(job('2026-12-16').isBeforeServiceDay(today), isFalse);
      expect(job('2026-12-17').isBeforeServiceDay(today), isFalse);
      expect(job('').isBeforeServiceDay(today), isFalse);
      expect(serviceDateLabel('2026-12-16'), '12/16/2026');
      expect(serviceDateLabel(''), 'Date not set');
    },
  );
}
