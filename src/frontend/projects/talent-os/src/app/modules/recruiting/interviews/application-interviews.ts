import { ChangeDetectionStrategy, Component, OnInit, inject, input, output, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { InterviewDto, RecruitingService } from 'api';
import { UiButton } from 'ui';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { PERMISSIONS } from '../../../core/permissions';
import { InterviewDialog } from './interview-dialog';
import { InterviewRows } from './interview-rows';

/** Співбесіди одного кандидата в картці найму. */
@Component({
  selector: 'app-application-interviews',
  imports: [TranslocoPipe, UiButton, HasPermissionDirective, InterviewDialog, InterviewRows],
  template: `
    <section class="card">
      <header><h2>{{ 'interviews.title' | transloco }}</h2>
        @if (active()) {
          <button *hasPermission="perms.applicationMove" uiButton variant="primary" type="button" (click)="planning.set(true)" data-test="plan">{{ 'interviews.plan' | transloco }}</button>
        }
      </header>
      @if (items().length > 0) { <app-interview-rows [items]="items()" [showCandidate]="false" [showDay]="true" (changed)="load()" /> }
      @else if (loaded()) { <p class="ui-mute">{{ 'interviews.noneYet' | transloco }}</p> }
    </section>
    @if (planning()) {
      <app-interview-dialog [applicationId]="applicationId()" [candidateName]="candidateName()" (closed)="planning.set(false)" (saved)="planning.set(false); load()" />
    }
  `,
  styles: `
    .card { border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; font-size: 13px; }
    header { display: flex; justify-content: space-between; align-items: center; margin-bottom: 6px; }
    h2 { font-size: 14px; font-weight: 600; margin: 0; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ApplicationInterviews implements OnInit {
  readonly applicationId = input.required<string>();
  readonly candidateName = input('');
  readonly active = input(true);
  readonly count = output<number>();

  private readonly api = inject(RecruitingService);
  protected readonly perms = PERMISSIONS;
  protected readonly items = signal<InterviewDto[]>([]);
  protected readonly loaded = signal(false);
  protected readonly planning = signal(false);

  ngOnInit(): void { this.load(); }

  protected load(): void {
    this.api.listInterviews({ applicationId: this.applicationId() }).subscribe((r) => {
      // Найближчі заплановані вгорі, решта — від найновішої.
      const planned = r.filter((i) => i.status === 'planned');
      this.items.set([...planned, ...r.filter((i) => i.status !== 'planned').reverse()]);
      this.loaded.set(true);
      this.count.emit(planned.length);
    });
  }
}
