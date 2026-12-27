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

  Future<String?> read(String key) async {
    final file = _file(key);
    return await file.exists() ? file.readAsString() : null;
  }

  Future<void> write(String key, String value) async {
    final file = _file(key);
    // اسم مؤقت فريد: كتابتين لنفس المفتاح سوا ما بيلمسوا نفس الملف.
    final temp = File('${file.path}.$pid.${_counter++}.tmp');
    await temp.writeAsString(value, flush: true);
    await temp.rename(file.path);
  }

  Future<void> remove(String key) async {
    final file = _file(key);
    if (await file.exists()) await file.delete();
  }

  Future<List<String>> keys() async => [
        await for (final f in directory.list())
          if (f is File && f.path.endsWith('.json')) Uri.decodeComponent(f.uri.pathSegments.last.replaceFirst(RegExp(r'\.json$'), ''))
      ];
}
