class LanPeer {
  const LanPeer({
    required this.deviceId,
    required this.deviceName,
    required this.platform,
    required this.role,
    required this.address,
    required this.lastSeen,
    required this.protocolVersion,
  });

  final String deviceId;
  final String deviceName;
  final String platform;
  final String role;
  final String address;
  final DateTime lastSeen;
  final int protocolVersion;

  String get endpointLabel => '$address · $platform';
}
