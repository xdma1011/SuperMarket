import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:spkt_core/src/disk_files_io.dart';

void main() {
  late Directory dir;
  setUp(() => dir = Directory.systemTemp.createTempSync('spkt'));
  tearDown(() => dir.deleteSync(recursive: true));

  test('كتابة وقراءة ومسح، والمفتاح الغريب ما بيطلع برّا المجلد', () async {
    final files = DiskFiles(dir);
    await files.write('sale.1', 'بيعة');
    await files.write('sale.1', 'بيعة معدّلة');
    await files.write('../برّا/x', 'y');
    expect(await DiskFiles(dir).read('sale.1'), 'بيعة معدّلة');
    expect(await files.keys(), unorderedEquals(['sale.1', '../برّا/x']));
    expect(dir.listSync(), hasLength(2), reason: 'ولا ملف مؤقت ضايل، ولا إشي برّا المجلد');
    await files.remove('sale.1');
    await files.remove('sale.1');
    expect(await files.read('sale.1'), isNull);
  });

  test('انقطاع بنص الكتابة: القديم بيضل سليم والنص المكتوب ما بينقرا', () async {
    final files = DiskFiles(dir);
    await files.write('sale.1', 'سليمة');
    File('${dir.path}/sale.1.json.99.0.tmp').writeAsStringSync('{"نص');
    expect(await files.read('sale.1'), 'سليمة');
    expect(await files.keys(), ['sale.1']);
  });

  test('كتابات متزامنة لنفس المفتاح: قيمة كاملة وحدة', () async {
    final files = DiskFiles(dir);
    await Future.wait([
      for (var i = 0; i < 50; i++) ...[files.write('k', '$i' * 5000), files.read('k')]
    ]);
    final value = (await files.read('k'))!;
    expect(value, '49' * 5000, reason: 'آخر كتابة هي اللي بتضل');
    expect(dir.listSync(), hasLength(1));
  });

  test('ملف ماسكه برنامج تاني لحظات: الكتابة بتستنى وبتنجح', () async {
    final files = DiskFiles(dir);
    await files.write('k', 'قديم');
    final held = await File('${dir.path}/k.json').open();
    final writing = files.write('k', 'جديد');
    await Future<void>.delayed(const Duration(milliseconds: 150));
    await held.close();
    await writing;
    expect(await files.read('k'), 'جديد');
  });
}
