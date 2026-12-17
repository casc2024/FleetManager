import 'package:flutter_test/flutter_test.dart';
import 'package:strata_driver/core/app_config.dart';
import 'package:strata_driver/domain/models.dart';
import 'package:strata_driver/domain/ticket_parser.dart';

void main() {
  test('Capture follows the assigned load limit, not order totals', () {
    AssignedJob sample(
      int? loads,
      int captured, {
      String status = 'In progress',
      int? legacy,
    }) => AssignedJob(
      sessionId: 'test',
      job: {
        'id': 1,
        'status': status,
        if (loads != null) 'plannedLoads': loads,
        if (legacy != null) 'requestedLoads': legacy,
      },
      order: {'requestedLoads': 9},
      tickets: List.generate(captured, (i) => <String, dynamic>{'id': i + 1}),
      messages: [],
      fetchedAt: DateTime.now(),
    );
    expect(sample(1, 0).canCapture, isTrue);
    expect(sample(1, 1).canCapture, isFalse);
    expect(sample(1, 1).executionActive, isTrue);
    expect(sample(2, 1).canCapture, isTrue);
    expect(sample(2, 2).canCapture, isFalse);
    expect(sample(0, 0, legacy: 3).canCapture, isFalse);
    expect(sample(null, 1, legacy: 1).canCapture, isFalse);
    expect(sample(null, 1).canCapture, isTrue);
    expect(sample(2, 0, status: 'Cancelled').canCapture, isFalse);
  });

  test('Voided tickets remain in history but release their assigned load', () {
    final job = AssignedJob(
      sessionId: 'test',
      job: {'id': 1, 'status': 'In progress', 'plannedLoads': 1},
      order: {},
      tickets: [
        {'id': 1, 'status': 'Voided', 'hasPhoto': true},
      ],
      messages: [],
      fetchedAt: DateTime.now(),
    );
    expect(job.tickets.length, 1);
    expect(job.activeTicketCount, 0);
    expect(job.canCapture, isTrue);
  });
  test('Rosser BOL extracts the printed net total instead of gross or tare', () {
    final result = TicketParser.parse('''Heidelberg Materials
Plant: U683
BOL 1962573648
ROSSER
10/29/2026
Customer: 60331252 JCK BATCH PLANT LLC
Order: 6101298463
Product: 56000306 TX367 - 3/8 WASHED GRAVEL
Pounds Tons
Gross 78280 39.14
Tare 30420 15.21
Net 47860 23.93
23.93 Ton
Reference Ticket Number: 0
Vehicle: 117631
''');
    expect(result.number, '1962573648');
    expect(result.tons, closeTo(23.93, .0001));
    expect(
      TicketParser.parse('BOL 19625 73648\n23.93 Ton').number,
      '1962573648',
    );
    expect(
      TicketParser.parse(
        'Gross\nTare\nNet\n78280\n30420\n47860\n39.14\n15.21\n23.93\n23.93 Ton',
      ).tons,
      23.93,
    );
    expect(TicketParser.parse('23,93 Ton').tons, 23.93);
    expect(TicketParser.parse('23.93 Ton\n24.93 Ton').tons, isNull);
    expect(TicketParser.parse('23930 kg\n23.93 Ton').tons, isNull);
  });

  test('Native OCR may recognize zero in the Time Out label', () {
    expect(TicketParser.parse('Time 0ut: 7:23 AM').time, '07:23');
    expect(TicketParser.parse('Time 0ut: 7:23 PM').time, '19:23');
    expect(TicketParser.parse('Time 0ut: 29:73').time, isNull);
  });
  test('Column blocks from native OCR become weight rows', () {
    final lines = [
      (text: 'Pounds', left: 200.0, top: 50.0, height: 20.0),
      (text: 'Gross', left: 0.0, top: 100.0, height: 20.0),
      (text: 'Tare', left: 0.0, top: 150.0, height: 20.0),
      (text: 'Net', left: 0.0, top: 200.0, height: 20.0),
      (text: '83620', left: 200.0, top: 102.0, height: 20.0),
      (text: '28820', left: 200.0, top: 151.0, height: 20.0),
      (text: '54800', left: 200.0, top: 202.0, height: 20.0),
      (text: 'Tons', left: 400.0, top: 51.0, height: 20.0),
      (text: '41.81', left: 400.0, top: 101.0, height: 20.0),
      (text: '14.41', left: 400.0, top: 150.0, height: 20.0),
      (text: '27.40', left: 400.0, top: 201.0, height: 20.0),
    ];
    final result = TicketParser.parse(TicketParser.orderOcrLines(lines));
    expect(result.tons, closeTo(27.4, .001));
    expect(result.grossLb, 83620);
    expect(result.tareLb, 28820);
  });
  test('Numeric BOL keeps all digits when native OCR inserts spaces', () {
    expect(
      TicketParser.parse('BOL 19753 58999\nNet 27.40 Ton').number,
      '1975358999',
    );
    expect(
      TicketParser.parse('Ticket # 1234 5678\nDate: 12/5/2026').number,
      '12345678',
    );
    expect(TicketParser.parse('BOL ABC-1234').number, 'ABC-1234');
  });
  const token = '1234567890abcdef1234567890abcdef';
  test('Job links accept only explicit secure driver URLs', () {
    final link = JobLink.parse(
      'https://dispatch.example.com/dispatch-driver/$token',
    );
    expect(
      link.endpoint('/ticket').path,
      '/api/dispatch/workspace/mobile/$token/ticket',
    );
    expect(link.toString(), isNot(contains(token)));
    for (final value in [
      'http://dispatch.example.com/dispatch-driver/$token',
      'https://user:password@dispatch.example.com/dispatch-driver/$token',
      'https://dispatch.example.com/dispatch-driver/$token?redirect=evil',
      'https://dispatch.example.com/dispatch-driver/$token#token',
      'https://dispatch.example.com/dispatch-driver/bad',
      'javascript:alert(1)',
    ]) {
      expect(() => JobLink.parse(value), throwsA(isA<AppFailure>()));
    }
    expect(
      () => JobLink.parse('http://10.0.2.2/dispatch-driver/$token'),
      throwsA(isA<AppFailure>()),
    );
    expect(
      JobLink.parse(
        'http://10.0.2.2/dispatch-driver/$token',
        allowLocalHttp: true,
      ).origin.host,
      '10.0.2.2',
    );
    expect(
      () => JobLink.parse(
        'http://example.com/dispatch-driver/$token',
        allowLocalHttp: true,
      ),
      throwsA(isA<AppFailure>()),
    );
  });
  test('OCR reads original BOL pounds and US tons consistently', () {
    final result = TicketParser.parse('''Heidelberg Materials
BOL 1975358999
12/5/2026
Time Out 7:23
Product: TX389 ASTM C-33 MAN SAND
Pounds Tons
Gross 83620 41.81
Tare 28820 14.41
Net 54800 27.40''');
    expect(result.number, '1975358999');
    expect(result.tons, closeTo(27.4, .0001));
    expect(result.grossLb, 83620);
    expect(result.tareLb, 28820);
    expect(result.date, '2026-12-05');
    expect(result.time, '07:23');
    expect(result.warnings, isEmpty);
  });
  test(
    'OCR does not guess unlabeled weights or silently convert metric units',
    () {
      expect(TicketParser.parse('Ticket # 123456\nNet 27.40').tons, isNull);
      final metric = TicketParser.parse('Net 27400 kg');
      expect(metric.tons, isNull);
      expect(metric.warnings, isNotEmpty);
      final mismatch = TicketParser.parse(
        'Pounds\nGross 83620\nTare 28820\nNet 30 Ton',
      );
      expect(mismatch.warnings, isNotEmpty);
    },
  );
}
