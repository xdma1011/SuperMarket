import { ActivatedRouteSnapshot, convertToParamMap } from '@angular/router';
import { SearchRouteReuseStrategy, findSearchHit } from './search-navigation';

describe('search-navigation', () => {
  const config = { path: 'customers' };
  const route = (params: Record<string, string>, routeConfig: object = config) =>
    ({ routeConfig, queryParamMap: convertToParamMap(params) }) as unknown as ActivatedRouteSnapshot;
  const strategy = new SearchRouteReuseStrategy();

  it('بحث جديد على نفس الصفحة بيعيد فتحها، ونفس البحث لأ', () => {
    expect(strategy.shouldReuseRoute(route({ search: 'ب' }), route({ search: 'أ' }))).toBeFalse();
    expect(strategy.shouldReuseRoute(route({ search: 'أ' }), route({}))).toBeFalse();
    expect(strategy.shouldReuseRoute(route({ search: 'أ' }), route({ search: 'أ' }))).toBeTrue();
  });

  it('الإطار (shell) ما بينعاد بناؤه', () => {
    const shell = { path: '', children: [] };
    expect(strategy.shouldReuseRoute(route({ search: 'ب' }, shell), route({ search: 'أ' }, shell))).toBeTrue();
  });

  it('بيلاقي سطر النص بالضبط، مش الأشباه', () => {
    const root = document.createElement('div');
    root.innerHTML = '<table><tr id="a"><td>خصم 10</td></tr><tr id="b"><td><b> خصم 1 </b></td></tr></table>';
    expect(findSearchHit(root, 'خصم 1')?.id).toBe('b');
    expect(findSearchHit(root, 'مش موجود')).toBeNull();
  });
});
