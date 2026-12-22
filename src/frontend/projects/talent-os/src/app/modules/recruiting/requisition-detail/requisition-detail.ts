import { ChangeDetectionStrategy, Component, OnInit, computed, inject, input, signal } from '@angular/core';
import { FormControl, FormGroup, ReactiveFormsModule } from '@angular/forms';
import { RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { RecruitingService, RequisitionDto, RequisitionVersionDto } from 'api';
import { Observable } from 'rxjs';
import { UiButton, UiFormField, UiPageHeader, UiToastService } from 'ui';
import { HasPermissionDirective } from '../../../core/auth/has-permission.directive';
import { KyivDatePipe, UahPipe } from '../../../core/format/format.pipes';
import { PERMISSIONS } from '../../../core/permissions';
import { requirementSections } from '../applications/hiring-card';
import { advertSalaryText } from '../advert-salary';
import { customFields } from '../requisition-content/requisition-content';
import { RequisitionStatusBadge } from '../requisition-status-badge';
import { ListMemory } from '../../../core/list-state';

/** Ключі полів, значення яких відрізняється від попередньої версії (`headcount` — кількість осіб). */
export function changedFields(version: RequisitionVersionDto, previous?: RequisitionVersionDto): string[] {
  if (!previous) return [];
  const a = (version.fields ?? {}) as Record<string, unknown>;
  const b = (previous.fields ?? {}) as Record<string, unknown>;
  const keys = [...new Set([...Object.keys(a), ...Object.keys(b)])].filter((k) => JSON.stringify(a[k]) !== JSON.stringify(b[k]));
  return [...(Number(version.headcount) !== Number(previous.headcount) ? ['headcount'] : []), ...keys];
}

@Component({
  selector: 'app-requisition-detail',
  imports: [
    ReactiveFormsModule, RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiFormField, HasPermissionDirective,
    RequisitionStatusBadge, KyivDatePipe, UahPipe,
  ],
  templateUrl: './requisition-detail.html',
  styleUrl: './requisition-detail.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequisitionDetail implements OnInit {
  protected readonly back = inject(ListMemory);
  /** Параметр маршруту `:id` (withComponentInputBinding). */
  readonly id = input.required<string>();

  private readonly api = inject(RecruitingService);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);

  protected readonly perms = PERMISSIONS;
  protected readonly requisition = signal<RequisitionDto | null>(null);
  protected readonly busy = signal(false);
  /** Яке рішення з коментарем вводиться: відхилення чи повернення на доопрацювання. */
  protected readonly asking = signal<'reject' | 'return' | null>(null);
  protected readonly custom = computed(() => customFields(this.requisition()?.fields));
  private readonly history = signal<RequisitionVersionDto[]>([]);
  /** Версії змісту, нові першими; для кожної — які поля змінилися проти попередньої. */
  protected readonly versions = computed(() => this.history().map((v, i, all) => ({ ...v, changes: changedFields(v, all[i + 1]).map((k) => this.fieldLabel(k)) })));
  protected readonly reason = new FormControl('', { nonNullable: true });
  protected readonly sections = computed(() => requirementSections(this.requisition()?.fields));
  /** Поля БВ-1: тип вакансії, очікувана дата повернення, потреба в бронюванні. */
  protected readonly meta = computed(() => {
    const f = (this.requisition()?.fields ?? {}) as Record<string, unknown>;
    return {
      vacancyType: typeof f['vacancyType'] === 'string' ? (f['vacancyType'] as string) : null,
      expectedReturnDate: typeof f['expectedReturnDate'] === 'string' ? (f['expectedReturnDate'] as string) : null,
      reservationNeeded: typeof f['reservationNeeded'] === 'boolean' ? (f['reservationNeeded'] as boolean) : null,
    };
  });

  /** Вилка для оголошення (Q-282): редагують C&B, керівник найму, HR-адміністратор (сервер — `canEditAdvertSalary`); решта бачить текстом. */
  protected readonly advertText = computed(() => advertSalaryText(this.i18n, this.requisition()));
  protected readonly advertForm = new FormGroup({
    min: new FormControl<number | null>(null),
    max: new FormControl<number | null>(null),
    note: new FormControl('', { nonNullable: true }),
  });
  protected readonly advertError = signal<string | null>(null);

  ngOnInit(): void {
    this.api.getRequisition({ id: this.id() }).subscribe((r) => this.setRequisition(r));
    this.api.listRequisitionVersions({ id: this.id() }).subscribe((v) => this.history.set(v));
  }

  private fieldLabel(key: string): string {
    const path = `requisitions.form.${key}`;
    const label = this.i18n.translate(path);
    return label === path ? this.i18n.translate('requisitions.versions.other') : label;
  }

  protected ask(mode: 'reject' | 'return'): void {
    this.reason.reset('');
    this.asking.set(mode);
  }

  protected saveAdvert(): void {
    const { min, max, note } = this.advertForm.getRawValue();
    const lo = min === null || (min as unknown) === '' ? null : Number(min);
    const hi = max === null || (max as unknown) === '' ? null : Number(max);
    if ((lo !== null && lo < 0) || (hi !== null && hi < 0)) return this.advertError.set('requisitions.advert.negative');
    if (lo !== null && hi !== null && lo > hi) return this.advertError.set('requisitions.advert.minGreaterThanMax');
    this.advertError.set(null);
    this.run(
      this.api.setRequisitionAdvertSalary({ id: this.id(), body: { min: lo, max: hi, note: note.trim() || null } }),
      'requisitions.advert.saved',
    );
  }

  private setRequisition(r: RequisitionDto): void {
    // Відповідь дії не містить шляху підрозділу: лишаємо той, що прийшов із карткою.
    this.requisition.set(r.departmentPath?.length ? r : { ...r, departmentPath: this.requisition()?.departmentPath ?? [] });
    this.advertForm.setValue({
      min: r.advertSalaryMin == null ? null : Number(r.advertSalaryMin),
      max: r.advertSalaryMax == null ? null : Number(r.advertSalaryMax),
      note: r.advertSalaryNote ?? '',
    });
  }

  protected submit(): void {
    this.run(this.api.submitRequisition({ id: this.id() }), 'requisitions.detail.submitted');
  }

  protected approve(): void {
    this.run(this.api.approveRequisition({ id: this.id() }), 'requisitions.detail.approved');
  }

  protected decide(mode: 'reject' | 'return'): void {
    this.reason.markAsTouched();
    const comment = this.reason.value.trim();
    if (!comment) return;
    const params = { id: this.id(), body: { comment } };
    this.run(
      mode === 'reject' ? this.api.rejectRequisition(params) : this.api.returnRequisition(params),
      mode === 'reject' ? 'requisitions.detail.rejected' : 'requisitions.detail.returned',
      () => this.asking.set(null),
    );
  }

  private run(call: Observable<RequisitionDto>, messageKey: string, done?: () => void): void {
    if (this.busy()) return;
    this.busy.set(true);
    call.subscribe({
      next: (r) => {
        this.setRequisition(r);
        this.toast.success(this.i18n.translate(messageKey));
        this.busy.set(false);
        done?.();
      },
      error: () => this.busy.set(false),
    });
  }
}
