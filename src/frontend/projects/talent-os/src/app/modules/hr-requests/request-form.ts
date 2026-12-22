import { HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, DestroyRef, ElementRef, Injector, OnInit, afterNextRender, computed, inject, input, signal } from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { Router, RouterLink } from '@angular/router';
import { TranslocoPipe, TranslocoService } from '@jsverse/transloco';
import { DepartmentDto, HrRequestCardDto, HrRequestLinkDto, HrRequestPersonDto, HrRequestTypeDto, HrRequestsService, OrgService } from 'api';
import { Subject, catchError, debounceTime, distinctUntilChanged, firstValueFrom, of, switchMap } from 'rxjs';
import { UiButton, UiEmptyState, UiFormField, UiIcon, UiPageHeader, UiToastService } from 'ui';
import { AuthService } from '../../core/auth/auth.service';
import { PERMISSIONS } from '../../core/permissions';
import { EMPLOYMENT_TYPES, HR_STYLES, REQUEST_FIELDS, cleanForm, missingFields, num, quiet, showProblem } from './hr-requests-common';
import { RequestDialog } from './request-dialog';
import { RequestFields } from './request-fields';

/**
 * «Новий запит» (`/hr-requests/new?type=&personId=`) і редагування чернетки (`/hr-requests/:id/edit`).
 * Крок 1: плитки видів і плитки-посилання; крок 2: працівник з області, форма виду, файли. Чернетку можна зберегти без перевірки,
 * «Надіслати» перевіряє обов'язкові поля й для звільнення просить підтвердити конфіденційність.
 */
@Component({
  selector: 'app-request-form',
  imports: [RouterLink, TranslocoPipe, UiPageHeader, UiButton, UiEmptyState, UiFormField, UiIcon, RequestFields, RequestDialog],
  template: `
    <ui-page-header [title]="(draftId() ? 'hrRequests.form.editTitle' : 'hrRequests.form.title') | transloco" [subtitle]="'hrRequests.form.subtitle' | transloco" [crumbs]="'hrRequests.list.title' | transloco" />

    @if (off()) {
      <ui-empty-state icon="info" [title]="'hrRequests.off.title' | transloco" [description]="'hrRequests.off.text' | transloco" data-test="requests-off" />
    } @else if (!typeCode()) {
      <div class="tiles" data-test="type-tiles">
        @for (t of types(); track t.code) {
          <button type="button" class="tile" (click)="chooseType(t.code)" [attr.data-test]="'type-' + t.code">
            <strong>{{ 'hrRequests.types.' + t.code | transloco }}</strong>
            <span class="mute small">{{ t.description }}</span>
            <span class="chip">{{ 'hrRequests.form.sla' | transloco: { days: num(t.slaDays) } }}</span>
          </button>
        }
        @for (l of links(); track l.code) {
          <a class="tile link" [routerLink]="l.route" [attr.data-test]="'link-' + l.code">
            <strong>{{ l.title }}</strong>
            <span class="mute small">{{ 'hrRequests.form.otherModule' | transloco }}</span>
          </a>
        }
      </div>
      @if (loaded() && types().length === 0) { <ui-empty-state icon="info" [title]="'hrRequests.form.noTypes' | transloco" /> }
    } @else {
      <div class="card form" data-test="request-form">
        <div class="row">
          <h2 class="grow" data-test="form-type">{{ 'hrRequests.types.' + typeCode() | transloco }}</h2>
          @if (!draftId()) { <button uiButton variant="ghost" size="sm" type="button" (click)="resetType()" data-test="type-change">{{ 'hrRequests.form.changeType' | transloco }}</button> }
        </div>
        @if (typeCode() === 'dismissal') {
          <p class="notice warn" data-test="dismissal-warning"><ui-icon name="alert" [size]="14" /> {{ 'hrRequests.form.dismissalWarning' | transloco }}</p>
        }

        <section class="stack" data-test="subject-block">
          <h3>{{ 'hrRequests.form.subject' | transloco }}@if (subjectRequired()) { <span class="req"> *</span> }</h3>
          @if (subject(); as s) {
            <div class="row" data-test="subject-chosen">
              <strong>{{ s.fullName }}</strong><span class="mute">{{ s.positionName }} · {{ s.departmentName }}</span>
              @if (!draftId()) { <button uiButton variant="ghost" size="sm" type="button" (click)="resetSubject()" data-test="subject-change">{{ 'hrRequests.form.change' | transloco }}</button> }
            </div>
          } @else {
            <ui-form-field #sq [label]="'hrRequests.form.searchPerson' | transloco" [error]="missingKeys().includes('subject') ? ('hrRequests.form.subjectRequired' | transloco) : ''">
              <input [id]="sq.controlId" type="search" autocomplete="off" (input)="query$.next($any($event.target).value)" [attr.aria-invalid]="missingKeys().includes('subject') ? 'true' : null" [attr.aria-describedby]="missingKeys().includes('subject') ? sq.controlId + '-error' : null" data-test="subject-search" />
            </ui-form-field>
            @if (hits().length) {
              <ul class="results" data-test="subject-results">
                @for (h of hits(); track h.personId + (h.employmentId ?? '')) {
                  <li><button type="button" (click)="pickSubject(h)" [disabled]="needsEmployment() && !h.employmentId" data-test="subject-option">
                    <strong>{{ h.fullName }}</strong><span class="mute"> {{ h.positionName }} · {{ h.departmentName }}</span></button></li>
                }
              </ul>
            } @else if (asked() && !searching()) { <span class="mute small">{{ 'hrRequests.form.noPeople' | transloco }}</span> }
            @if (!subjectRequired()) {
              <ui-form-field #dp [label]="'hrRequests.form.orDepartment' | transloco" [error]="missingKeys().includes('department') ? ('app.required' | transloco) : ''">
                <select [id]="dp.controlId" (change)="departmentId.set($any($event.target).value)" [attr.aria-invalid]="missingKeys().includes('department') ? 'true' : null" [attr.aria-describedby]="missingKeys().includes('department') ? dp.controlId + '-error' : null" data-test="subject-department">
                  <option value="">—</option>
                  @for (d of departments(); track d.id) { <option [value]="d.id" [selected]="departmentId() === d.id">{{ d.name }}</option> }
                </select>
              </ui-form-field>
            }
          }
        </section>

        <section class="stack">
          <h3>{{ 'hrRequests.form.fields' | transloco }}</h3>
          <app-request-fields [type]="typeCode()!" [(values)]="values" [departments]="departments()" [missing]="missingKeys()" [personNames]="personNames()" />
        </section>

        <section class="stack" data-test="files-block">
          <h3>{{ 'hrRequests.form.files' | transloco }}</h3>
          @if (draftId()) {
            <ul class="files">
              @for (f of card()?.files ?? []; track f.fileId) {
                <li data-test="draft-file"><ui-icon name="file-text" [size]="14" /> <span class="grow">{{ f.name }}</span>
                  <button uiButton variant="ghost" size="sm" type="button" (click)="removeFile(f.fileId)" data-test="file-remove">{{ 'hrRequests.form.remove' | transloco }}</button></li>
              }
            </ul>
            <input type="file" (change)="upload($any($event.target))" data-test="file-input" />
          } @else { <span class="mute small" data-test="files-hint">{{ 'hrRequests.form.filesAfterSave' | transloco }}</span> }
        </section>

        @if (conflict()) {
          <p class="notice warn" id="form-conflict" role="alert" tabindex="-1" data-test="form-conflict"><ui-icon name="alert" [size]="14" /> {{ 'hrRequests.conflict' | transloco }}</p>
        }
        <div class="row">
          <button uiButton variant="primary" type="button" [disabled]="busy()" [attr.aria-describedby]="conflict() ? 'form-conflict' : null" (click)="submit()" data-test="form-submit">{{ 'hrRequests.form.submit' | transloco }}</button>
          <button uiButton type="button" [disabled]="busy()" [attr.aria-describedby]="conflict() ? 'form-conflict' : null" (click)="saveDraft()" data-test="form-save">{{ 'hrRequests.form.saveDraft' | transloco }}</button>
          <a uiButton variant="ghost" routerLink="/hr-requests">{{ 'app.cancel' | transloco }}</a>
        </div>
      </div>
    }

    @if (confirming()) {
      <app-request-dialog [title]="'hrRequests.form.dismissalConfirmTitle' | transloco" [message]="'hrRequests.form.dismissalWarning' | transloco"
        [withText]="false" [focusCancel]="true" [danger]="true" [confirmLabel]="'hrRequests.form.submit' | transloco" (confirmed)="confirmDismissal()" (closed)="confirming.set(false)" />
    }
  `,
  styles: `${HR_STYLES}
    h3 { font-size: 12px; font-weight: 600; color: var(--ui-mute); margin: 0; }
    .req { color: var(--ui-bad); }
    .tiles { display: grid; grid-template-columns: repeat(auto-fill, minmax(260px, 1fr)); gap: 12px; }
    .tile { text-align: left; background: var(--ui-bg); border: 1px solid var(--ui-line); border-radius: var(--ui-r-2); padding: 14px 16px; display: flex; flex-direction: column; gap: 6px; cursor: pointer; font: 13px var(--ui-sans); color: var(--ui-ink); text-decoration: none; align-items: flex-start; }
    .tile:hover { border-color: var(--ui-acc); background: var(--ui-acc-2); }
    .tile.link { border-style: dashed; }
    .form { max-width: 720px; gap: 18px; }
    .results { list-style: none; margin: 0; padding: 4px; border: 1px solid var(--ui-line); border-radius: 7px; background: var(--ui-bg); max-height: 220px; overflow: auto; }
    .results button { width: 100%; text-align: left; border: 0; background: none; padding: 6px 8px; border-radius: 6px; cursor: pointer; font: 13px var(--ui-sans); }
    .results button:hover:not(:disabled) { background: var(--ui-bg-3); }
    .results button:disabled { opacity: 0.5; cursor: not-allowed; }
    .files { list-style: none; margin: 0; padding: 0; display: flex; flex-direction: column; gap: 4px; }
    .files li { display: flex; gap: 8px; align-items: center; }
  `,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class RequestForm implements OnInit {
  readonly id = input<string>();
  readonly type = input<string>();
  readonly personId = input<string>();
  readonly search = input<string>();

  private readonly api = inject(HrRequestsService);
  private readonly org = inject(OrgService);
  private readonly auth = inject(AuthService);
  private readonly router = inject(Router);
  private readonly toast = inject(UiToastService);
  private readonly i18n = inject(TranslocoService);
  private readonly destroyRef = inject(DestroyRef);
  private readonly injector = inject(Injector);
  private readonly host = inject<ElementRef<HTMLElement>>(ElementRef);

  protected readonly num = num;
  protected readonly types = signal<HrRequestTypeDto[]>([]);
  protected readonly links = signal<HrRequestLinkDto[]>([]);
  protected readonly loaded = signal(false);
  protected readonly off = signal(false);
  protected readonly departments = signal<DepartmentDto[]>([]);
  protected readonly values = signal<Record<string, unknown>>({});
  /** Імена обраних у формі працівників (наставник) з картки чернетки: API повертає їх окремо від форми. */
  protected readonly personNames = signal<Record<string, string>>({});
  protected readonly subject = signal<HrRequestPersonDto | null>(null);
  protected readonly departmentId = signal('');
  protected readonly card = signal<HrRequestCardDto | null>(null);
  protected readonly draftId = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly missingKeys = signal<string[]>([]);
  protected readonly confirming = signal(false);
  /** Чернетку змінили в іншому місці (409): показуємо «Запит змінився…» і перечитуємо актуальний стан. */
  protected readonly conflict = signal(false);
  protected readonly query$ = new Subject<string>();
  protected readonly hits = signal<HrRequestPersonDto[]>([]);
  protected readonly asked = signal(false);
  protected readonly searching = signal(false);

  private readonly chosen = signal<string | null>(null);
  /** Вид, обраний на кроці 1 (query-параметр `type` або вибір плитки), або вид чернетки. */
  protected readonly typeCode = computed(() => this.chosen());
  protected readonly typeInfo = computed(() => this.types().find((t) => t.code === this.chosen()));
  protected readonly subjectRequired = computed(() => (this.typeInfo()?.subject ?? 'required') === 'required');
  protected readonly needsEmployment = computed(() => EMPLOYMENT_TYPES.includes(this.chosen() ?? ''));
  private version: number | string = 0;

  ngOnInit(): void {
    this.query$.pipe(
      debounceTime(250), distinctUntilChanged(),
      switchMap((q) => {
        if (q.trim().length < 2) { this.asked.set(false); return of(null); }
        this.searching.set(true);
        return this.api.listHrRequestPeople({ search: q.trim() }).pipe(catchError(() => of(null)));
      }),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe((page) => { this.hits.set(page?.items ?? []); this.searching.set(false); this.asked.set(page !== null); });

    if (this.auth.hasPermission(PERMISSIONS.orgRead)) this.org.listDepartments().subscribe((d) => this.departments.set(d));
    void this.init();
  }

  private async init(): Promise<void> {
    try {
      const t = await firstValueFrom(this.api.listHrRequestTypes({}, quiet()));
      this.types.set(t.types);
      this.links.set(t.links);
    } catch (e) {
      if (e instanceof HttpErrorResponse && e.status === 404) this.off.set(true);
    }
    this.loaded.set(true);
    const id = this.id();
    if (id) { await this.loadDraft(id); return; }
    const code = this.type();
    if (code && REQUEST_FIELDS[code]) {
      this.chosen.set(code);
      const person = this.personId();
      if (person) this.preselect(person, this.search());
    }
  }

  private async loadDraft(id: string): Promise<void> {
    const c = await firstValueFrom(this.api.getHrRequest({ id }));
    this.applyCard(c);
    this.chosen.set(c.typeCode);
    this.values.set({ ...(c.form ?? {}) });
    this.personNames.set({ ...(c.personNames ?? {}) });
    this.draftId.set(c.id);
    if (c.subjectName) {
      this.subject.set({
        personId: c.subjectPersonId ?? '', employmentId: c.subjectEmploymentId, fullName: c.subjectName, positionName: c.positionName, departmentId: c.departmentId, departmentName: c.departmentName,
      });
    } else this.departmentId.set(c.departmentId);
  }

  /** Працівник з кабінету («Запит щодо працівника…»): шукаємо за ПІБ і вибираємо особу з `personId`. */
  private preselect(personId: string, search?: string): void {
    if (!search) return;
    this.api.listHrRequestPeople({ search }).pipe(catchError(() => of(null))).subscribe((page) => {
      const hit = page?.items.find((p) => p.personId === personId && (p.employmentId || !this.needsEmployment()));
      if (hit) this.subject.set(hit);
    });
  }

  private applyCard(c: HrRequestCardDto): void {
    this.card.set(c);
    this.version = c.version;
  }

  protected chooseType(code: string): void {
    this.chosen.set(code);
    this.values.set({});
    void this.router.navigate([], { queryParams: { type: code }, queryParamsHandling: 'merge', replaceUrl: true });
    const person = this.personId();
    if (person && !this.subject()) this.preselect(person, this.search());
  }

  protected resetType(): void {
    this.chosen.set(null);
    this.subject.set(null);
    void this.router.navigate([], { queryParams: { type: null }, queryParamsHandling: 'merge', replaceUrl: true });
  }

  protected pickSubject(p: HrRequestPersonDto): void {
    this.subject.set(p);
    this.hits.set([]);
    this.missingKeys.update((k) => k.filter((x) => x !== 'subject'));
  }

  protected resetSubject(): void { this.subject.set(null); this.asked.set(false); }

  /** Створює чернетку або оновлює наявну; повертає id. */
  private async persist(): Promise<string> {
    const code = this.chosen()!;
    const form = cleanForm(REQUEST_FIELDS[code], this.values());
    const subject = this.subject();
    const employmentId = subject?.employmentId ?? null;
    const departmentId = !subject && this.departmentId() ? this.departmentId() : null;
    const id = this.draftId();
    const card = id
      ? await firstValueFrom(this.api.updateHrRequest({ id, body: { version: this.version, subjectEmploymentId: employmentId, departmentId, form } }, quiet()))
      : await firstValueFrom(this.api.createHrRequest({ body: { type: code, subjectEmploymentId: employmentId, departmentId, form } }, quiet()));
    this.applyCard(card);
    this.draftId.set(card.id);
    return card.id;
  }

  protected async saveDraft(): Promise<void> {
    if (this.busy()) return;
    // Чернетка може бути неповною, але без працівника чи підрозділу сервер її не прийме.
    if (this.showMissing(this.missingSubject())) return;
    this.busy.set(true);
    this.conflict.set(false);
    try {
      const first = !this.draftId();
      const id = await this.persist();
      this.toast.success(this.i18n.translate('hrRequests.form.saved'));
      if (first) void this.router.navigate(['/hr-requests', id, 'edit'], { replaceUrl: true });
    } catch (e) { await this.onFailure(e); } finally { this.busy.set(false); }
  }

  /** 409 — «Запит змінився» і перечитування чернетки; інші помилки (тихі запити) — toast з ProblemDetails. */
  private async onFailure(e: unknown): Promise<void> {
    if (e instanceof HttpErrorResponse && e.status === 409) {
      this.conflict.set(true);
      const id = this.draftId();
      // Введене не стираємо: оновлюємо лише версію й стан чернетки, щоб повторне збереження пройшло.
      if (id) { try { this.applyCard(await firstValueFrom(this.api.getHrRequest({ id }, quiet()))); } catch { /* лишаємо як є */ } }
      setTimeout(() => document.getElementById('form-conflict')?.focus());
      return;
    }
    showProblem(this.toast, this.i18n, e);
  }

  private missingSubject(): string[] {
    if (this.subject()) return [];
    if (this.subjectRequired()) return ['subject'];
    return this.departmentId() ? [] : ['department'];
  }

  /** Позначає незаповнені поля й ставить фокус на перше з них; `true` — є що заповнити. */
  private showMissing(keys: string[]): boolean {
    this.missingKeys.set(keys);
    if (keys.length) afterNextRender(() => this.host.nativeElement.querySelector<HTMLElement>('[aria-invalid="true"]')?.focus(), { injector: this.injector });
    return keys.length > 0;
  }

  protected submit(): void {
    if (this.busy()) return;
    if (this.showMissing([...this.missingSubject(), ...missingFields(this.chosen()!, this.values())])) return;
    if (this.chosen() === 'dismissal') { this.confirming.set(true); return; }
    void this.send();
  }

  protected confirmDismissal(): void {
    this.confirming.set(false);
    void this.send();
  }

  private async send(): Promise<void> {
    this.busy.set(true);
    this.conflict.set(false);
    try {
      const id = await this.persist();
      await firstValueFrom(this.api.submitHrRequest({ id }, quiet()));
      this.toast.success(this.i18n.translate('hrRequests.form.sent'));
      void this.router.navigate(['/hr-requests', id]);
    } catch (e) { await this.onFailure(e); } finally { this.busy.set(false); }
  }

  protected async upload(input: HTMLInputElement): Promise<void> {
    const file = input.files?.[0];
    const id = this.draftId();
    if (!file || !id) return;
    try {
      this.applyCard(await firstValueFrom(this.api.uploadHrRequestFile({ id, body: { file } })));
    } catch { /* interceptor */ }
    input.value = '';
  }

  protected async removeFile(fileId: string): Promise<void> {
    const id = this.draftId();
    if (!id) return;
    try { this.applyCard(await firstValueFrom(this.api.deleteHrRequestFile({ id, fileId }))); } catch { /* interceptor */ }
  }
}
