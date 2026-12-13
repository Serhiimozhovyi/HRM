import { ChangeDetectionStrategy, Component, ElementRef, OnInit, computed, inject, signal } from '@angular/core';
import { toSignal } from '@angular/core/rxjs-interop';
import { FormControl, ReactiveFormsModule } from '@angular/forms';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { CandidateListItemDto, RecruitingService } from 'api';
import { UiButton, UiCell, UiColumn, UiDataTable, UiFormField, UiPageHeader } from 'ui';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { KyivDatePipe } from '../../../core/format/format.pipes';
import { listState } from '../../../core/list-state';
import { PERMISSIONS } from '../../../core/permissions';
import { CandidatePeek } from './candidate-peek';

const PAGE_SIZE = 20;

@Component({
  selector: 'app-candidate-list',
  imports: [
    ReactiveFormsModule, RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiDataTable, UiCell, UiFormField,
    HasPermissionDirective, KyivDatePipe, CandidatePeek,
  ],
  template: `
    <ui-page-header [title]="'candidates.title' | transloco" [subtitle]="'candidates.subtitle' | transloco">
      <a *hasPermission="perms.candidateWrite" uiButton variant="primary" routerLink="new" data-test="new-candidate">
        {{ 'candidates.create' | transloco }}
      </a>
    </ui-page-header>

    <form class="search" (submit)="$event.preventDefault(); find()">
      <ui-form-field #q [label]="'candidates.search' | transloco">
        <input [id]="q.controlId" [formControl]="search" type="search" data-test="search" />
      </ui-form-field>
      <button uiButton type="submit">{{ 'candidates.find' | transloco }}</button>
    </form>

    <ui-data-table
      [caption]="'candidates.title' | transloco"
      [columns]="columns"
      [rows]="rows()"
      [hasMore]="nextCursor() !== null"
      [loading]="loading()"
      [clickable]="true"
      rowKey="id"
      [activeKey]="peekId()"
      [emptyTitle]="'candidates.empty' | transloco"
      [emptyDescription]="'candidates.emptyText' | transloco"
      [loadMoreLabel]="'candidates.loadMore' | transloco"
      [loadingLabel]="'app.loading' | transloco"
      (loadMore)="load()"
      (rowActivate)="open($any($event))"
    >
      <ng-template uiCell="phones" let-row>{{ $any(row).phones.join(', ') }}</ng-template>
      <ng-template uiCell="createdAt" let-row>{{ $any(row).createdAt | kyivDate }}</ng-template>
    </ui-data-table>

    @if (peekId(); as cid) {
      <app-candidate-peek [candidateId]="cid" [fallbackName]="peekName()" (closed)="closePeek()" (changed)="reload()" />
    }
  `,
  styles: `.search { display: flex; gap: 8px; align-items: flex-end; margin-bottom: 12px; max-width: 520px; ui-form-field { flex: 1; } }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CandidateList implements OnInit {
  private readonly api = inject(RecruitingService);
  private readonly router = inject(Router);
  private readonly i18n = inject(TranslocoService);
  private readonly route = inject(ActivatedRoute);
  private readonly host = inject(ElementRef<HTMLElement>);
  private readonly query = toSignal(this.route.queryParamMap, { initialValue: this.route.snapshot.queryParamMap });
  /** Відкрита швидка картка кандидата (?peek=id): посилання можна передати, «Назад» закриває панель. */
  protected readonly peekId = computed(() => this.query().get('peek'));
  protected readonly peekName = computed(() => this.rows().find((r) => r.id === this.peekId())?.fullName ?? null);

  protected readonly perms = PERMISSIONS;
  /** Пошук і довжина списку — в адресі (`?q=…&pg=2`): «Назад» із картки відновлює їх. */
  private readonly ls = listState('candidates');
  protected readonly search = new FormControl('', { nonNullable: true });
  protected readonly rows = signal<CandidateListItemDto[]>([]);
  protected readonly nextCursor = signal<string | null>(null);
  protected readonly loading = signal(false);
  private seq = 0;

  protected readonly columns: UiColumn[] = ['fullName', 'email', 'phones', 'city', 'sourceCode', 'createdAt'].map((k) => ({
    key: k, header: this.i18n.translate(`candidates.columns.${k}`), mono: k === 'createdAt',
  }));

  ngOnInit(): void {
    this.search.setValue(this.ls.text('q'));
    this.load(true);
  }

  /** Пошук за формою — новий запит з першої сторінки й у адресі. */
  protected find(): void {
    // пошук (ПІБ, email, телефон) — лише в пам'яті вкладки, не в адресі
    this.ls.setText('q', this.search.value.trim());
    void this.ls.set({});
    this.reload();
  }

  protected reload(): void {
    this.rows.set([]);
    this.nextCursor.set(null);
    this.load(true);
  }

  /** `reset` — новий пошук з першої сторінки: попередній запит скасовується (його відповідь відкидається). */
  protected load(reset = false): void {
    if (this.loading() && !reset) return;
    const seq = ++this.seq;
    this.loading.set(true);
    const cursor = reset ? undefined : (this.nextCursor() ?? undefined);
    this.api.listCandidates({
      search: this.search.value.trim() || undefined, cursor, limit: PAGE_SIZE,
    }).subscribe({
      next: (p) => {
        if (seq !== this.seq) return;
        this.rows.update((r) => (reset ? p.items : [...r, ...p.items]));
        this.nextCursor.set(p.nextCursor ?? null);
        this.loading.set(false);
        if (this.ls.pageLoaded(!cursor, !!p.nextCursor)) this.load();
      },
      error: () => { if (seq === this.seq) this.loading.set(false); },
    });
  }

  /** Рядок відкриває швидку картку без переходу; повна картка кандидата — з панелі. */
  protected open(row: CandidateListItemDto): void {
    this.ls.opened(row.id, true);
    void this.router.navigate([], { relativeTo: this.route, queryParams: { peek: row.id }, queryParamsHandling: 'merge', replaceUrl: !!this.peekId() });
  }

  protected closePeek(): void {
    const id = this.peekId();
    void this.router.navigate([], { relativeTo: this.route, queryParams: { peek: null }, queryParamsHandling: 'merge', replaceUrl: true }).then(() => {
      // після того, як пастка фокуса панелі поверне фокус, ставимо його на рядок, з якого відкривали
      setTimeout(() => (this.host.nativeElement as HTMLElement).querySelector<HTMLElement>(`tr[data-row="${id}"]`)?.focus());
    });
  }
}
