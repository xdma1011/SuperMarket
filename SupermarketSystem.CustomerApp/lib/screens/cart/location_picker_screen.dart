import 'package:flutter/material.dart';
import 'package:flutter_map/flutter_map.dart';
import 'package:latlong2/latlong.dart';
import '../../services/location_service.dart';

/// خريطة مجانية (OpenStreetMap - بلا مفتاح API، راجع نقاش صاحب المشروع)
/// لاختيار موقع التسليم يدويًا. تفتح افتراضيًا على موقع الزبون الحالي
/// (GPS) لو متاح، وإلا على مركز افتراضي.
class LocationPickerScreen extends StatefulWidget {
  final LatLng? initial;
  const LocationPickerScreen({super.key, this.initial});

  @override
  State<LocationPickerScreen> createState() => _LocationPickerScreenState();
}

class _LocationPickerScreenState extends State<LocationPickerScreen> {
  static const _defaultCenter = LatLng(31.9539, 35.9106); // عمّان - نقطة بداية افتراضية فقط.

  late LatLng _selected = widget.initial ?? _defaultCenter;
  final _mapController = MapController();

  @override
  void initState() {
    super.initState();
    if (widget.initial == null) _goToCurrentLocation();
  }

  Future<void> _goToCurrentLocation() async {
    try {
      final position = await LocationService.instance.getCurrentPosition();
      if (position == null || !mounted) return;
      final current = LatLng(position.latitude, position.longitude);
      setState(() => _selected = current);
      _mapController.move(current, 16);
    } catch (_) {
      // بلا GPS أو صلاحية: الزبون بيحدد موقعه بإيده على الخريطة.
    }
  }

  @override
  Widget build(BuildContext context) {
    return Scaffold(
      appBar: AppBar(
        title: const Text('وين نوصّل؟'),
        actions: [IconButton(tooltip: 'موقعي الحالي', icon: const Icon(Icons.my_location), onPressed: _goToCurrentLocation)],
      ),
      body: FlutterMap(
        mapController: _mapController,
        options: MapOptions(
          initialCenter: _selected,
          initialZoom: 13,
          onTap: (tapPosition, point) => setState(() => _selected = point),
        ),
        children: [
          TileLayer(
            urlTemplate: 'https://tile.openstreetmap.org/{z}/{x}/{y}.png',
            userAgentPackageName: 'com.supermarket.customer_app',
          ),
          MarkerLayer(
            markers: [
              Marker(point: _selected, width: 40, height: 40, alignment: Alignment.topCenter, child: const Icon(Icons.location_pin, color: Color(0xFFB14A22), size: 40)),
            ],
          ),
        ],
      ),
      bottomNavigationBar: Padding(
        padding: const EdgeInsets.all(16),
        child: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.stretch, children: [
          const Text('اضغط على الخريطة لتحديد المكان بالضبط.', textAlign: TextAlign.center),
          const SizedBox(height: 10),
          FilledButton(onPressed: () => Navigator.of(context).pop(_selected), child: const Text('وصّلوا لهون')),
        ]),
      ),
    );
  }
}
