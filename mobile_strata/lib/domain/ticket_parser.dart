class TicketSuggestions {
  const TicketSuggestions({
    this.number,
    this.tons,
    this.grossLb,
    this.tareLb,
    this.date,
    this.time,
    this.material,
    this.warnings = const [],
  });
  final String? number;
  final double? tons;
  final double? grossLb;
  final double? tareLb;
  final String? date;
  final String? time;
  final String? material;
  final List<String> warnings;
}

abstract final class TicketParser {
  /// OCR often reads table columns as separate blocks. Restore visual rows.
  static String orderOcrLines(
    Iterable<({String text, double left, double top, double height})> input,
  ) {
    final lines = input.where((l) => l.text.trim().isNotEmpty).toList()
      ..sort((a, b) => (a.top + a.height / 2).compareTo(b.top + b.height / 2));
    final rows =
        <List<({String text, double left, double top, double height})>>[];
    for (final line in lines) {
      final row = rows.isEmpty ? null : rows.last;
      final first = row?.first;
      final tolerance = first == null
          ? 0
          : (first.height < line.height ? first.height : line.height) * .55;
      if (first != null &&
          ((line.top + line.height / 2) - (first.top + first.height / 2))
                  .abs() <=
              tolerance) {
        row!.add(line);
      } else {
        rows.add([line]);
      }
    }
    return rows
        .map((row) {
          row.sort((a, b) => a.left.compareTo(b.left));
          return row.map((l) => l.text.trim()).join(' ');
        })
        .join('\n');
  }

  static double? _amount(String value) {
    final normalized =
        RegExp(r',\d{1,2}$').hasMatch(value) && !value.contains('.')
        ? value.replaceFirst(',', '.')
        : value.replaceAll(',', '');
    return double.tryParse(normalized);
  }

  static TicketSuggestions parse(String raw) {
    final lines = raw.split(RegExp(r'\r?\n'));
    final ids = RegExp(
      r'\b(?:B[O0]L|(?:scale\s*)?ticket\s*(?:no\.?|number|#)?)[ \t:#.-]*\s*([A-Z0-9][A-Z0-9-]{3,39})\b',
      caseSensitive: false,
    ).allMatches(raw).where((m) => RegExp(r'\d').hasMatch(m[1]!));
    // ML Kit can insert spaces inside a printed numeric BOL/ticket number.
    final numericId = RegExp(
      r'\b(?:B[O0]L|(?:scale\s*)?ticket\s*(?:no\.?|number|#)?)[ \t:#.-]*(\d[\d \t]*\d)[ \t]*$',
      caseSensitive: false,
      multiLine: true,
    ).firstMatch(raw)?[1]?.replaceAll(RegExp(r'[ \t]'), '');
    final warnings = <String>[];
    ({double? lb, double? tons})? weight(String label) {
      final pattern = label == 'tare'
          ? '(?:tare|are)'
          : label == 'net'
          ? '(?:net|jet)'
          : label;
      for (var i = 0; i < lines.length; i++) {
        final match = RegExp(
          '\\b$pattern\\b\\s*(?:weight|wt\\.?)?\\s*[:=]?\\s*(.*)',
          caseSensitive: false,
        ).firstMatch(lines[i]);
        if (match == null) continue;
        final tail = match[1]!;
        final values = RegExp(r'\d[\d,]*(?:\.\d+)?')
            .allMatches(tail)
            .map((m) => _amount(m[0]!))
            .whereType<double>()
            .toList();
        if (values.isEmpty) continue;
        if (RegExp(
          r'\b(?:kg|kilograms?|metric)\b',
          caseSensitive: false,
        ).hasMatch(tail)) {
          warnings.add('Verify the metric weight conversion to US tons.');
          continue;
        }
        if (values.length >= 2 &&
            values[0] > 500 &&
            values[1] <= 250 &&
            (values[0] / 2000 - values[1]).abs() <= .02) {
          return (lb: values[0], tons: values[1]);
        }
        if (!RegExp('^$label\\b', caseSensitive: false).hasMatch(match[0]!)) {
          continue;
        }
        if (values.length == 1 &&
            RegExp(
              r'\b(?:short\s*)?tons?\b',
              caseSensitive: false,
            ).hasMatch(tail)) {
          return (lb: null, tons: values.first);
        }
        final header = lines.sublist(i < 5 ? 0 : i - 5, i + 1).join(' ');
        if (RegExp(
              r'\b(?:lbs?|pounds)\b',
              caseSensitive: false,
            ).hasMatch(header) &&
            values.first <= 500000) {
          return (lb: values.first, tons: values.first / 2000);
        }
      }
      return null;
    }

    final gross = weight('gross'), tare = weight('tare'), net = weight('net');
    var grossLb = gross?.lb, tareLb = tare?.lb, tons = net?.tons;
    if (grossLb != null && tareLb != null) {
      final calculated = (grossLb - tareLb) / 2000;
      if (calculated <= 0 ||
          calculated > 250 ||
          (tons != null && (tons - calculated).abs() > .02)) {
        warnings.add('Weights do not match. Check gross, tare and net.');
        grossLb = tareLb = null;
      } else {
        tons = calculated;
      }
    }
    // A printed standalone total remains readable when OCR splits the weight table.
    if (tons == null &&
        !RegExp(
          r'\b(?:kg|kilograms?|metric|tonnes?)\b',
          caseSensitive: false,
        ).hasMatch(raw)) {
      final totals =
          RegExp(
                r'(?:^|\n)[ \t]*(\d+(?:[.,]\d{1,3})?)[ \t]*(?:short[ \t]*)?tons?\b',
                caseSensitive: false,
              )
              .allMatches(raw)
              .map((m) => _amount(m[1]!))
              .whereType<double>()
              .where((v) => v > 0 && v <= 250)
              .toSet();
      if (totals.length == 1) tons = totals.single;
    }
    if (tons != null && (tons <= 0 || tons > 250)) tons = null;
    String? date;
    final d = RegExp(r'\b(\d{1,2})[/-](\d{1,2})[/-](20\d{2})\b')
        .firstMatch(raw);
    if (d != null) {
      final day = int.parse(d[2]!),
          month = int.parse(d[1]!),
          year = int.parse(d[3]!);
      final parsed = DateTime.utc(year, month, day);
      if (parsed.year == year && parsed.month == month && parsed.day == day) {
        date = '${d[3]}-${d[1]!.padLeft(2, '0')}-${d[2]!.padLeft(2, '0')}';
      }
    }
    String? time;
    final t = RegExp(
      r'\b(?:time\s*[o0]ut|[o0]ut\s*time|ticket\s*time)\s*[:=]?\s*(\d{1,2}):(\d{2})\s*(AM|PM)?\b',
      caseSensitive: false,
    ).firstMatch(raw);
    if (t != null) {
      var hour = int.parse(t[1]!);
      if (t[3] != null && hour >= 1 && hour <= 12) {
        hour = hour % 12 + (t[3]!.toUpperCase() == 'PM' ? 12 : 0);
      }
      if (hour < 24 && int.parse(t[2]!) < 60) {
        time = '${hour.toString().padLeft(2, '0')}:${t[2]}';
      }
    }
    return TicketSuggestions(
      number: numericId != null && numericId.length <= 40
          ? numericId
          : ids.isEmpty
          ? null
          : ids.first[1],
      tons: tons,
      grossLb: grossLb,
      tareLb: tareLb,
      date: date,
      time: time,
      material: RegExp(
        r'(?:^|\n)\s*(?:product|material)\s*[:#]\s*([^\n]{2,120})',
        caseSensitive: false,
      ).firstMatch(raw)?[1]?.trim(),
      warnings: warnings,
    );
  }
}
