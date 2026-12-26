// الكاشير لازم يفتح بلا نت: ملفات التطبيق بتنحفظ على الجهاز. الشبكة أول (التحديث بيوصل فورًا)، والمحفوظ لو ما ردّت خلال 4 ثواني.
// طلبات السيرفر (/api/) ما بتنلمس أبدًا: ولا سعر ولا بيعة بتيجي من هون.
const CACHE = 'cashier-shell-v1';
const SHELL = [
  './', 'flutter_bootstrap.js', 'main.dart.js', 'manifest.json', 'version.json', 'favicon.png',
  'canvaskit/canvaskit.js', 'canvaskit/canvaskit.wasm', 'canvaskit/chromium/canvaskit.js', 'canvaskit/chromium/canvaskit.wasm',
  'assets/AssetManifest.bin.json', 'assets/FontManifest.json', 'assets/fonts/MaterialIcons-Regular.otf', 'assets/fonts/fallback/Roboto-Regular.ttf',
  'assets/packages/spkt_core/assets/fonts/NotoSansArabic-Regular.ttf', 'assets/packages/spkt_core/assets/fonts/NotoSansArabic-Bold.ttf',
];

self.addEventListener('install', event => {
  event.waitUntil(caches.open(CACHE).then(cache => cache.addAll(SHELL.map(url => new Request(url, { cache: 'reload' })))));
  self.skipWaiting();
});

self.addEventListener('activate', event => {
  event.waitUntil(
    caches.keys()
      .then(keys => Promise.all(keys.filter(key => key.startsWith('cashier-shell-') && key !== CACHE).map(key => caches.delete(key))))
      .then(() => self.clients.claim())
  );
});

self.addEventListener('fetch', event => {
  const { request } = event;
  const url = new URL(request.url);
  if (request.method !== 'GET' || url.origin !== self.location.origin || url.pathname.includes('/api/')) return;
  const key = request.mode === 'navigate' ? './' : request;
  const fromNetwork = fetch(request).then(async response => {
    if (response.ok) (await caches.open(CACHE)).put(key, response.clone());
    return response;
  });
  const saved = () => caches.match(key, { ignoreSearch: true });
  const slow = new Promise(resolve => setTimeout(resolve, 4000)).then(saved);
  event.respondWith(
    Promise.race([fromNetwork, slow.then(hit => hit || fromNetwork)]).catch(async () => (await saved()) || Response.error())
  );
  event.waitUntil(fromNetwork.catch(() => {}));
});
