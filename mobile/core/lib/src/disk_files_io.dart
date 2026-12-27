import 'dart:io';

/// تخزين الكمبيوتر (ويندوز/لينوكس): ملف لكل مفتاح، بكتابة ذرّية.
///
/// shared_preferences على ويندوز بيكتب **كل** البيانات بملف واحد وفوق القديم مباشرة: انقطاع كهربا بنص الكتابة كان بيضيّع كل
/// البيعات المعلّقة سوا. هون: ملف مؤقت، flush للقرص، وبعدها استبدال - يا القديم كامل يا الجديد كامل، وبيعة ما بتأثر على غيرها.
class DiskFiles {
  final Directory directory;
  int _counter = 0;
  DiskFiles(this.directory) {
    directory.createSync(recursive: true);
  }

  /// null على التلفون (تخزين أندرويد ذرّي أصلًا) وبالاختبارات (تخزين وهمي).
  static DiskFiles? open() {
    if (!Platform.isWindows && !Platform.isLinux) return null;
    final env = Platform.environment;
    if (env.containsKey('FLUTTER_TEST')) return null;
    final custom = env['SPKT_DATA_DIR'];
    if (custom != null) return DiskFiles(Directory(custom));
    final root = Platform.isWindows ? env['LOCALAPPDATA'] : (env['XDG_DATA_HOME'] ?? '${env['HOME']}/.local/share');
    final app = Platform.resolvedExecutable.split(RegExp(r'[/\\]')).last.replaceFirst(RegExp(r'\.exe$'), '');
    return DiskFiles(Directory('$root${Platform.pathSeparator}$app'));
  }

  File _file(String key) => File('${directory.path}${Platform.pathSeparator}${Uri.encodeComponent(key)}.json');

  /// عملية وحدة بنفس الوقت لكل مفتاح: ويندوز بيرفض استبدال ملف مفتوح (قراءة أو كتابة تانية).
  final _queues = <String, Future<void>>{};
  Future<T> _inTurn<T>(String key, Future<T> Function() work) {
    final result = (_queues[key] ?? Future<void>.value()).then((_) => work());
    final done = result.then<void>((_) {}, onError: (Object _) {});
    _queues[key] = done;
    done.whenComplete(() {
      if (identical(_queues[key], done)) _queues.remove(key);
    });
    return result;
  }

  /// مضاد الفيروسات بيمسك الملف لحظات بعد كتابته: بنجرّب كم مرة (حوالي ثانية) قبل ما نقول فشل.
  static Future<T> _patiently<T>(Future<T> Function() work) async {
    for (var wait = 10;; wait *= 2) {
      try {
        return await work();
      } on FileSystemException {
        if (wait > 640) rethrow;
        await Future<void>.delayed(Duration(milliseconds: wait));
      }
    }
  }

  Future<String?> read(String key) => _inTurn(key, () async {
        final file = _file(key);
        return await file.exists() ? _patiently(file.readAsString) : null;
      });

  Future<void> write(String key, String value) => _inTurn(key, () async {
        final file = _file(key);
        // اسم مؤقت فريد: نسختين مفتوحات من البرنامج ما بيلمسوا نفس الملف المؤقت.
        final temp = File('${file.path}.$pid.${_counter++}.tmp');
        await temp.writeAsString(value, flush: true);
        await _patiently(() => temp.rename(file.path));
      });

  Future<void> remove(String key) => _inTurn(key, () async {
        final file = _file(key);
        if (await file.exists()) await _patiently(file.delete);
      });

  Future<List<String>> keys() async => [
        await for (final f in directory.list())
          if (f is File && f.path.endsWith('.json')) Uri.decodeComponent(f.uri.pathSegments.last.replaceFirst(RegExp(r'\.json$'), ''))
      ];
}
