import { EMPTY, Observable } from 'rxjs';
import { expand, reduce } from 'rxjs/operators';
import { ApiClient, QueryParams } from './api-client.service';
import { ApiController } from './api-controller.enum';

/** أكبر صفحة بيقبلها السيرفر (PagedRequest.MaxPageSize). */
export const MAX_PAGE_SIZE = 500;

/**
 * كل الصفوف لقوائم الاختيار (أصناف، موردين، فروع، زباين): السيرفر بيقصّ الصفحة، فالطلب مرة وحدة كان يخفي كل شي بعدها -
 * محل فيه أكتر أصناف ما كان يلاقي نصها بشاشة المشتريات. بيجيب الصفحة الأولى وبيكمّل لحد totalCount.
 */
export function allPages<T extends { items: unknown[] }>(
  apiClient: ApiClient,
  controller: ApiController,
  operation: string,
  queryParams: QueryParams = {}
): Observable<T> {
  const total = (page: T) => (page as { totalCount?: number } | null)?.totalCount ?? 0;
  let loaded = 0;

  return apiClient.get<T>(controller, operation, undefined, { ...queryParams, pageSize: MAX_PAGE_SIZE }).pipe(
    expand((page, index) => {
      const count = page?.items?.length ?? 0;
      loaded += count;
      return count > 0 && loaded < total(page)
        ? apiClient.get<T>(controller, operation, undefined, { ...queryParams, pageNumber: index + 2, pageSize: MAX_PAGE_SIZE })
        : EMPTY;
    }),
    reduce((all, page) => ({ ...all, items: [...all.items, ...page.items] }))
  );
}
