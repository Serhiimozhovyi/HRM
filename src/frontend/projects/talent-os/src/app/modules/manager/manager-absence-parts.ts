import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { AbsenceFreshnessDto } from 'api';
import { KyivDatePipe } from '../../core/format/format.pipes';
import { ABSENCE_STYLES } from './manager-common';

/**
 * Давність відсутностей: «Відсутності з імпорту від <дата, час>»; старші за поріг бекенда (`stale`, 48 год) підсвічені,
 * без жодного імпорту — підказка, хто й де завантажує дані; імпорт є не для всіх джерел області — дата невідома, теж підсвічено.
 */
@Component({
  selector: 'app-absence-freshness',
  imports: [TranslocoPipe, KyivDatePipe],
  template: `
    @if (freshness(); as f) {
      @if (f.partial) {
        <p class="fresh stale" data-stale="true" data-test="absence-coverage">
          {{ 'manager.absenceFresh.coverage' | transloco: { covered: f.coveredDepartments ?? 0, total: f.totalDepartments ?? 0 } }}
        </p>
      }
      @if (f.hasAnyImport && f.importedAt) {
        <p class="fresh" [class.stale]="f.stale" [attr.data-stale]="f.stale" data-test="absence-freshness">
          {{ (f.stale ? 'manager.absenceFresh.stale' : 'manager.absenceFresh.at') | transloco: { date: (f.importedAt | kyivDate: true) } }}
        </p>
      } @else if (f.hasAnyImport) {
        <p class="fresh stale" data-stale="true" data-test="absence-freshness-partial">{{ 'manager.absenceFresh.partial' | transloco }}</p>
      } @else {
        <p class="fresh" data-test="absence-freshness-none">{{ 'manager.absenceFresh.none' | transloco }}</p>
      }
    }
  `,
  styles: ABSENCE_STYLES,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AbsenceFreshness {
  readonly freshness = input<AbsenceFreshnessDto | null>(null);
}
