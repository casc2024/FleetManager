import 'package:flutter_test/flutter_test.dart';
import 'package:material_ui/material_ui.dart';
import 'package:strata_driver/presentation/widgets.dart';

void main() {
  testWidgets(
    'Site keeps name and displays complete address without truncation',
    (tester) async {
      await tester.pumpWidget(
        const MaterialApp(
          home: Scaffold(
            body: SiteLink(
              'Pickup Site',
              'Heidelberg Material Terrel',
              fullAddress: '14600 Pilgrim Road, Rosser, TX 75157',
            ),
          ),
        ),
      );
      expect(find.text('Heidelberg Material Terrel'), findsOneWidget);
      expect(find.text('14600 Pilgrim Road, Rosser, TX 75157'), findsOneWidget);
      expect(tester.takeException(), isNull);
    },
  );
  testWidgets('Existing sites without a separate address remain visible', (
    tester,
  ) async {
    await tester.pumpWidget(
      const MaterialApp(
        home: Scaffold(body: SiteLink('Drop-off Site', 'JCK Royce City')),
      ),
    );
    expect(find.text('JCK Royce City'), findsOneWidget);
    expect(tester.takeException(), isNull);
  });
}
