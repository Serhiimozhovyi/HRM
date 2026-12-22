import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { PERMISSIONS as P } from '../../core/permissions';
import { SectionNav, allowedPages } from '../../core/section-nav';

/** Сторінки розділу; права — ті самі, що в маршрутах (`veterans.routes.ts`). */
const PAGES = [
  { key: 'queues', url: '/veterans', perms: [P.veteransCaseWrite, P.veteransCaseAssign, P.veteransSuggestionHandle, P.veteransPostReview] },
  { key: 'cases', url: '/veterans/cases', perms: [P.veteransCaseRead] },
  { key: 'posts', url: '/veterans/posts', perms: [P.veteransPostReview] },
  { key: 'monitoring', url: '/veterans/monitoring', perms: [P.veteransMonitoringManage, P.veteransPostReview] },
] as const;

@Component({
  selector: 'app-veterans-nav',
  imports: [SectionNav, TranslocoPipe],
  template: `<app-section-nav [pages]="pages" [label]="'veteransDesk.nav.label' | transloco" testPrefix="vet-nav-" />`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class VeteransNav {
  private readonly i18n = inject(TranslocoService);
  protected readonly pages = allowedPages(PAGES).map((p) => ({ ...p, label: this.i18n.translate(`veteransDesk.nav.${p.key}`) }));
}
