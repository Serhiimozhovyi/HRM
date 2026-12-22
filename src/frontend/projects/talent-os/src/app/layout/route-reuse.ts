import { ActivatedRouteSnapshot, BaseRouteReuseStrategy } from '@angular/router';

/**
 * Перехід між двома картками одного виду (вкладки, пошук, сповіщення) створює сторінку заново: картки читають `id` один раз.
 * Маршрут, що сам стежить за зміною `id` (бічна панель зі стрілками), позначається `data: { keepOnParams: true }`.
 */
export class RecordReuseStrategy extends BaseRouteReuseStrategy {
  override shouldReuseRoute(future: ActivatedRouteSnapshot, curr: ActivatedRouteSnapshot): boolean {
    if (!super.shouldReuseRoute(future, curr)) return false;
    if (future.routeConfig?.data?.['keepOnParams']) return true;
    const own = (future.routeConfig?.path ?? '').split('/').filter((s) => s.startsWith(':')).map((s) => s.slice(1));
    return own.every((p) => future.params[p] === curr.params[p]);
  }
}
