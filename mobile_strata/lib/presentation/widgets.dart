import 'package:material_ui/material_ui.dart';
import 'package:intl/intl.dart';
import 'package:url_launcher/url_launcher.dart';

import '../domain/models.dart';
import 'theme.dart';

String displayTime(dynamic raw) {
  final date = DateTime.tryParse(raw?.toString() ?? '');
  return date == null
      ? 'Not recorded'
      : DateFormat('MM/dd/yyyy hh:mm a').format(date.toLocal());
}

String displayStatus(String status) =>
    const {
      'Sent': 'Pending acceptance',
      'Declined': 'Declined',
      'Paused': 'Paused',
      'Accepted': 'Accepted',
      'In progress': 'In progress',
      'Completed': 'Completed',
      'Cancelled': 'Cancelled',
      'Captured': 'Pending review',
      'Approved': 'Approved',
      'Flagged': 'Flagged',
      'Rejected': 'Rejected',
    }[status] ??
    status;

class ErrorNotice extends StatelessWidget {
  const ErrorNotice(this.message, {super.key});
  final String? message;
  @override
  Widget build(BuildContext context) => message == null
      ? const SizedBox.shrink()
      : Container(
          width: double.infinity,
          margin: const EdgeInsets.only(bottom: 16),
          padding: const EdgeInsets.all(14),
          decoration: BoxDecoration(
            color: const Color(0xFFFFF0F0),
            borderRadius: BorderRadius.circular(2),
          ),
          child: Text(
            message!,
            style: const TextStyle(color: Color(0xFF9E2334)),
          ),
        );
}

class SectionTitle extends StatelessWidget {
  const SectionTitle(this.text, {super.key, this.trailing});
  final String text;
  final Widget? trailing;
  @override
  Widget build(BuildContext context) => Padding(
    padding: const EdgeInsets.only(top: 8, bottom: 16),
    child: Row(
      children: [
        Expanded(
          child: Text(
            text,
            style: Theme.of(context).textTheme.titleLarge?.copyWith(
              fontWeight: FontWeight.w600,
              color: StrataTheme.navy,
            ),
          ),
        ),
        ?trailing,
      ],
    ),
  );
}

class DetailLine extends StatelessWidget {
  const DetailLine(this.label, this.value, {super.key});
  final String label, value;
  @override
  Widget build(BuildContext context) => Padding(
    padding: const EdgeInsets.only(bottom: 14),
    child: Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Text(
          label,
          style: const TextStyle(fontSize: 12, color: StrataTheme.gray),
        ),
        const SizedBox(height: 4),
        Text(value.isEmpty ? '—' : value, style: const TextStyle(fontSize: 16)),
      ],
    ),
  );
}

class SiteLink extends StatelessWidget {
  const SiteLink(
    this.label,
    this.address, {
    super.key,
    this.fence,
    this.fullAddress,
  });
  final String label, address;
  final String? fullAddress;
  final Json? fence;
  @override
  Widget build(BuildContext context) {
    final lat = fence == null ? null : number(fence!, 'latitude'),
        lon = fence == null ? null : number(fence!, 'longitude');
    final valid =
        lat != null && lon != null && lat.abs() <= 90 && lon.abs() <= 180;
    final query = valid
        ? '$lat,$lon'
        : (fullAddress?.trim().isNotEmpty == true
              ? fullAddress!.trim()
              : address);
    return Padding(
      padding: const EdgeInsets.only(bottom: 14),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(
            label,
            style: const TextStyle(fontSize: 12, color: StrataTheme.gray),
          ),
          TextButton.icon(
            style: TextButton.styleFrom(
              padding: EdgeInsets.zero,
              alignment: Alignment.centerLeft,
            ),
            icon: const Icon(Icons.location_on_outlined, size: 20),
            onPressed: query.isEmpty
                ? null
                : () async {
                    final uri = Uri.https('www.google.com', '/maps/search/', {
                      'api': '1',
                      'query': query,
                    });
                    if (!await launchUrl(
                          uri,
                          mode: LaunchMode.externalApplication,
                        ) &&
                        context.mounted) {
                      ScaffoldMessenger.of(context).showSnackBar(
                        const SnackBar(content: Text('No se pudo abrir Maps.')),
                      );
                    }
                  },
            label: Text(address.isEmpty ? query : address),
          ),
          if (fullAddress?.trim().isNotEmpty == true &&
              fullAddress!.trim() != address.trim())
            Text(fullAddress!.trim(), style: const TextStyle(fontSize: 16)),
          if (valid)
            Text(
              '${lat.toStringAsFixed(6)}, ${lon.toStringAsFixed(6)}',
              style: const TextStyle(fontSize: 12, color: StrataTheme.gray),
            ),
        ],
      ),
    );
  }
}

Future<bool> confirmAction(
  BuildContext context,
  String title,
  String content, {
  String action = 'Confirm',
}) async =>
    await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        title: Text(title),
        content: Text(content),
        actions: [
          TextButton(
            onPressed: () => Navigator.pop(c, false),
            child: const Text('Cancel'),
          ),
          FilledButton(
            onPressed: () => Navigator.pop(c, true),
            child: Text(action),
          ),
        ],
      ),
    ) ??
    false;
