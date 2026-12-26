import { ActivatedRouteSnapshot, BaseRouteReuseStrategy } from '@angular/router';

const SEARCH_PARAMS = ['search', 'focus', 'tab', 'report', 'branch'];

/** نتيجة بحث لنفس الصفحة المفتوحة (زبون تاني وإنت على صفحة الزبائن) لازم تعيد فتحها - الصفحات بتقرأ ?search= مرة وحدة. */
export class SearchRouteReuseStrategy extends BaseRouteReuseStrategy {
  override shouldReuseRoute(future: ActivatedRouteSnapshot, current: ActivatedRouteSnapshot): boolean {
    if (!super.shouldReuseRoute(future, current)) return false;
    const isPage = !!future.routeConfig && !future.routeConfig.children;
    return !isPage || SEARCH_PARAMS.every(name => {
      const next = future.queryParamMap.get(name);
      return next === null || next === current.queryParamMap.get(name);
    });
  }
}

const HIT_CLASS = 'search-hit';
const compact = (value: string) => value.replace(/\s+/g, ' ').trim();

/** أصغر سطر/كرت فيه النص بالضبط جوّا الصفحة. */
export function findSearchHit(root: HTMLElement, text: string): HTMLElement | null {
  const wanted = compact(text);
  const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
  while (walker.nextNode()) {
    const parent = walker.currentNode.parentElement;
    if (parent && !parent.closest('option, script, style') && compact(walker.currentNode.textContent ?? '') === wanted) {
      return parent.closest<HTMLElement>('tr, li, .card, .setting-row, .row') ?? parent;
    }
  }
  return null;
}

/** "?focus=نص": بعد ما الصفحة تحمّل بياناتها بتنزل على السطر وبتلوّنه شوي. */
export function focusSearchHit(text: string, attempts = 40): void {
  const root = document.querySelector<HTMLElement>('main.page-content');
  const hit = root ? findSearchHit(root, text) : null;
  if (hit) {
    hit.scrollIntoView({ block: 'center' });
    hit.classList.add(HIT_CLASS);
    setTimeout(() => hit.classList.remove(HIT_CLASS), 4000);
  } else if (attempts > 0) {
    setTimeout(() => focusSearchHit(text, attempts - 1), 200);
  }
}
