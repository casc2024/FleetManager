import 'dart:typed_data';

import 'models.dart';

abstract interface class DriverRepository {
  Future<Json?> driverBinding();
  Future<void> pairDriver(String link);
  Future<void> synchronizeAssignments();
  Future<void> disconnectDriver();
  Future<List<DriverSession>> sessions();
  Future<DriverSession> connect(String link);
  Future<void> disconnect(String sessionId);
  Future<AssignedJob> load(DriverSession session);
  Future<void> changeStatus(DriverSession session, String status);
  Future<void> sendMessage(DriverSession session, String message);
  Future<Uint8List> photo(DriverSession session, int ticketId);
  Future<void> voidTicket(DriverSession session, int ticketId, int revision);
  Future<void> queueTicket(DriverSession session, Json payload);
  Future<void> queueLocation(DriverSession session, DeviceFix fix);
  Future<List<PendingOperation>> pending();
  Future<int> synchronize();
  Future<void> retry(String id);
  Future<void> discard(String id);
}

abstract interface class DeviceServices {
  Future<PickedTicketPhoto?> pickTicket({
    required bool camera,
    void Function(PickedTicketPhoto photo)? onImageLoaded,
  });
  Future<PickedTicketPhoto?> recoverLostImage();
  Future<DeviceFix> currentLocation();
  Stream<DeviceFix> locations();
}
