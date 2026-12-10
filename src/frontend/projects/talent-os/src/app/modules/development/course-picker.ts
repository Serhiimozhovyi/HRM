import { ChangeDetectionStrategy, Component, OnDestroy, OnInit, inject, input, model, output, signal } from '@angular/core';
import { TranslocoPipe } from '@jsverse/transloco';
import { DevelopmentService, LearningCourseDto } from 'api';
import { UiFormField } from 'ui';
import { Subject, Subscription, debounceTime, distinctUntilChanged, switchMap, catchError, of } from 'rxjs';
import { quiet } from './development-common';

/** Вибір активного курсу каталогу: пошук за назвою (`GET /development/courses`) і список, що відповідає пошуку. */
@Component({
  selector: 'app-course-picker',
  imports: [TranslocoPipe, UiFormField],
  template: `
    <ui-form-field #s [label]="label()" [required]="true" [error]="error()">
      <input [id]="s.controlId" type="search" autocomplete="off" [placeholder]="'development.picker.search' | transloco"
             (input)="query$.next($any($event.target).value)" data-test="course-search" />
    </ui-form-field>
    <select size="5" [attr.aria-label]="label()" (change)="pick($any($event.target).value)" data-test="course-select">
      @for (c of courses(); track c.id) { <option [value]="c.id" [selected]="c.id === courseId()">{{ c.title }}</option> }
    </select>
    @if (loaded() && courses().length === 0) { <span class="mute small" data-test="course-none">{{ 'development.picker.none' | transloco }}</span> }
  `,
  styles: `:host { display: flex; flex-direction: column; gap: 6px; } select { width: 100%; } .mute { color: var(--ui-mute); } .small { font-size: 12px; }`,
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CoursePicker implements OnInit, OnDestroy {
  private readonly api = inject(DevelopmentService);
  readonly label = input.required<string>();
  readonly error = input('');
  readonly courseId = model('');
  readonly picked = output<LearningCourseDto | null>();
  readonly query$ = new Subject<string>();
  protected readonly courses = signal<LearningCourseDto[]>([]);
  protected readonly loaded = signal(false);
  private sub?: Subscription;

  ngOnInit(): void {
    this.sub = this.query$.pipe(
      debounceTime(250), distinctUntilChanged(),
      switchMap((q) => this.api.listLearningCourses({ q: q.trim() || undefined, status: 'active', limit: 50 }, quiet()).pipe(catchError(() => of(null)))),
    ).subscribe((p) => { this.courses.set(p?.items ?? []); this.loaded.set(true); });
    this.query$.next('');
  }

  ngOnDestroy(): void { this.sub?.unsubscribe(); }

  protected pick(id: string): void {
    this.courseId.set(id);
    this.picked.emit(this.courses().find((c) => c.id === id) ?? null);
  }
}
