{{flutter_js}}
{{flutter_build_config}}
// بلا service worker تبع Flutter: عنا sw.js. وcanvaskit من عنا مش من الإنترنت، عشان يفتح بلا نت.
_flutter.loader.load({ config: { canvasKitBaseUrl: 'canvaskit/' } });
