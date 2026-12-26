import { firstValueFrom, of } from 'rxjs';
import { allPages } from './all-pages';
import { ApiClient } from './api-client.service';
import { ApiController } from './api-controller.enum';

describe('allPages', () => {
  const rows = (from: number, count: number) => Array.from({ length: count }, (_, i) => from + i);

  it('بيجيب كل الصفحات لحد totalCount', async () => {
    const api = jasmine.createSpyObj<ApiClient>('ApiClient', ['get']);
    api.get.and.returnValues(
      of({ items: rows(0, 500), totalCount: 1100 }), of({ items: rows(500, 500), totalCount: 1100 }), of({ items: rows(1000, 100), totalCount: 1100 }));
    const result = await firstValueFrom(allPages<{ items: number[] }>(api, ApiController.Products, ''));
    expect(result.items).toEqual(rows(0, 1100));
    expect(api.get.calls.allArgs().map(a => a[3]?.['pageNumber'])).toEqual([undefined, 2, 3]);
  });

  it('صفحة وحدة = طلب واحد، وصفحة فاضية ما بتعلّق', async () => {
    const api = jasmine.createSpyObj<ApiClient>('ApiClient', ['get']);
    api.get.and.returnValue(of({ items: [], totalCount: 9 }));
    expect((await firstValueFrom(allPages<{ items: number[] }>(api, ApiController.Products, ''))).items).toEqual([]);
    expect(api.get).toHaveBeenCalledTimes(1);
  });
});
