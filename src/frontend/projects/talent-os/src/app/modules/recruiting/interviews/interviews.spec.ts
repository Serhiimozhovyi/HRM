import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { Type } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { InterviewDto, InterviewOptionsDto } from 'api';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { ApplicationInterviews } from './application-interviews';
import { InterviewDialog } from './interview-dialog';
import { addDays, byDay, kyivDay, kyivTime, weekStart } from './interview-time';
import { InterviewsFeatures } from './interviews-features';
import { InterviewsPage } from './interviews-page';

const future = `${addDays(kyivDay(new Date()), 1)}T08:00:00Z`;
const futureEnd = `${addDays(kyivDay(new Date()), 1)}T09:00:00Z`;
const options: InterviewOptionsDto = {
  people: [{ userId: 'u1', name: 'Олена Рекрутер', suggested: true }, { userId: 'u2', name: 'Ігор Інший', suggested: false }],
  slots: [{ startsAt: future, endsAt: futureEnd }], candidateHasEmail: true, lettersEnabled: true,
  calendarOn: false, calendarUnavailable: false, calendarUnknown: [],
};
const interview = (over: Partial<InterviewDto> = {}): InterviewDto => ({
  id: 'i1', applicationId: 'a1', candidateId: 'c1', candidateName: 'Тест Кандидат', vacancyId: 'v1', vacancyTitle: 'Агроном', departmentName: 'Полтава',
  kind: 'hr', format: 'online', place: 'https://meet.example/x', note: null, startsAt: future, endsAt: futureEnd, status: 'planned', cancelReason: null,
  participants: [{ userId: 'u1', name: 'Олена Рекрутер' }], notifyCandidate: true, canManage: true, ...over,
}) as InterviewDto;

describe('interviews', () => {
  let http: HttpTestingController;

  function setup(perms: string[] = ['recruiting.candidate.read', 'recruiting.application.move']): void {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]), provideTestI18n(), provideFakeAuth(perms)],
    });
    http = TestBed.inject(HttpTestingController);
  }
  function create<T>(type: Type<T>, inputs: Record<string, unknown> = {}): ComponentFixture<T> {
    const f = TestBed.createComponent(type);
    for (const [k, v] of Object.entries(inputs)) f.componentRef.setInput(k, v);
    f.detectChanges();
    return f;
  }
  const q = <E extends HTMLElement>(f: ComponentFixture<unknown>, name: string) => (f.nativeElement as HTMLElement).querySelector<E>(`[data-test="${name}"]`);
  const flushOptions = (f: ComponentFixture<unknown>, o = options) => {
    http.expectOne((r) => r.url.includes('/interview-options')).flush(o);
    f.detectChanges();
  };

  it('час і тиждень рахуються за Києвом', () => {
    expect(kyivTime('2026-12-22T08:00:00Z')).toBe('10:00');
    expect(kyivTime('2026-07-01T08:00:00Z')).toBe('11:00');
    expect(kyivDay('2026-12-22T22:30:00Z')).toBe('2026-12-23');
    expect(weekStart('2026-12-27')).toBe('2026-12-21');
    expect(weekStart('2026-12-21')).toBe('2026-12-21');
    expect(byDay([{ startsAt: '2026-12-23T08:00:00Z' }, { startsAt: '2026-12-22T08:00:00Z' }]).map((d) => d.day)).toEqual(['2026-12-22', '2026-12-23']);
  });

  it('нова співбесіда: запропоновані учасники обрані, без часу не зберігає, зі слотом надсилає', () => {
    setup();
    const f = create(InterviewDialog, { applicationId: 'a1' });
    flushOptions(f);
    expect(q(f, 'people')!.querySelectorAll('input:checked').length).toBe(1);
    const form = f.nativeElement.querySelector('form') as HTMLFormElement;
    form.dispatchEvent(new Event('submit'));
    f.detectChanges();
    http.expectNone((r) => r.method === 'POST');
    expect(q(f, 'slots')!.querySelector('[role="alert"]')).not.toBeNull();

    q(f, 'slots')!.querySelector<HTMLButtonElement>('.slot')!.click();
    f.detectChanges();
    form.dispatchEvent(new Event('submit'));
    const post = http.expectOne((r) => r.method === 'POST' && r.url.endsWith('/applications/a1/interviews'));
    expect(post.request.body).toMatchObject({ kind: 'hr', format: 'online', startsAt: future, participantIds: ['u1'], ignoreConflicts: false });
    post.flush(interview());
  });

  it('накладка: пояснення й свідоме призначення', () => {
    setup();
    const f = create(InterviewDialog, { applicationId: 'a1', interview: interview() });
    flushOptions(f);
    f.nativeElement.querySelector('form').dispatchEvent(new Event('submit'));
    http.expectOne((r) => r.method === 'PUT').flush({ code: 'interview_conflict', title: 'Час зайнятий: Олена Рекрутер' }, { status: 409, statusText: 'Conflict' });
    f.detectChanges();
    expect(q(f, 'conflict')!.textContent).toContain('Час зайнятий');
    q<HTMLButtonElement>(f, 'force')!.click();
    const put = http.expectOne((r) => r.method === 'PUT');
    expect(put.request.body.ignoreConflicts).toBe(true);
    put.flush(interview());
  });

  it('підказка про календар: підключено, не відповідає, людина без пошти', () => {
    setup();
    const f = create(InterviewDialog, { applicationId: 'a1' });
    flushOptions(f);
    expect(q(f, 'slots-hint')!.textContent).toContain('ще не підключений');
    f.destroy();
    const on = create(InterviewDialog, { applicationId: 'a1' });
    flushOptions(on, { ...options, calendarOn: true, calendarUnknown: ['Ігор Інший'] });
    expect(q(on, 'slots-hint')!.textContent).toContain('календарі Outlook');
    expect(q(on, 'calendar-unknown')!.textContent).toContain('Ігор Інший');
    on.destroy();
    const down = create(InterviewDialog, { applicationId: 'a1' });
    flushOptions(down, { ...options, calendarOn: true, calendarUnavailable: true });
    expect(q(down, 'slots-hint')!.textContent).toContain('не відповідає');
  });

  it('стан в Outlook видно в списку, а скасована каже лише про збій', () => {
    setup();
    const f = create(ApplicationInterviews, { applicationId: 'a1' });
    http.expectOne((r) => r.url.endsWith('/recruiting/interviews')).flush([
      interview({ calendarStatus: 'failed' }), interview({ id: 'i2', status: 'cancelled', calendarStatus: 'synced' }), interview({ id: 'i3', status: 'cancelled', calendarStatus: 'failed' }),
    ]);
    f.detectChanges();
    const notes = [...(f.nativeElement as HTMLElement).querySelectorAll('[data-test="outlook"]')].map((n) => n.textContent);
    expect(notes.length).toBe(2);
    expect(notes[0]).toContain('Не вдалося додати');
    expect(notes[1]).toContain('Видаліть її');
  });

  it('офіс без адреси не зберігається', () => {
    setup();
    const f = create(InterviewDialog, { applicationId: 'a1', interview: interview({ format: 'office', place: null }) });
    flushOptions(f);
    f.nativeElement.querySelector('form').dispatchEvent(new Event('submit'));
    http.expectNone((r) => r.method === 'PUT');
  });

  it('картка найму: скасування надсилає причину й перечитує список', () => {
    setup();
    const f = create(ApplicationInterviews, { applicationId: 'a1' });
    http.expectOne((r) => r.url.endsWith('/recruiting/interviews')).flush([interview()]);
    f.detectChanges();
    q<HTMLButtonElement>(f, 'cancel')!.click();
    f.detectChanges();
    q<HTMLButtonElement>(f, 'cancel-confirm')!.click();
    http.expectOne((r) => r.url.endsWith('/interviews/i1/cancel')).flush(interview({ status: 'cancelled' }));
    http.expectOne((r) => r.url.endsWith('/recruiting/interviews')).flush([]);
  });

  it('без права керувати дій немає', () => {
    setup(['recruiting.candidate.read']);
    const f = create(ApplicationInterviews, { applicationId: 'a1' });
    http.expectOne((r) => r.url.endsWith('/recruiting/interviews')).flush([interview({ canManage: false })]);
    f.detectChanges();
    expect(q(f, 'plan')).toBeNull();
    expect(q(f, 'move')).toBeNull();
    expect(q(f, 'ics')).not.toBeNull();
  });

  it('сторінка: минула без підсумку стоїть окремо', () => {
    setup();
    const f = create(InterviewsPage);
    const past = interview({ id: 'i0', startsAt: '2026-01-05T08:00:00Z', endsAt: '2026-01-05T09:00:00Z' });
    const reqs = http.match((r) => r.url.endsWith('/recruiting/interviews'));
    expect(reqs.length).toBe(2);
    expect(reqs[0].request.params.get('mine')).toBe('true');
    reqs[0].flush([]);
    reqs[1].flush([past]);
    f.detectChanges();
    expect(q(f, 'waiting')!.querySelector('[data-test="done"]')).not.toBeNull();
  });

  it('вимкнений тогл ховає модуль, інша помилка ні', async () => {
    setup();
    const s = TestBed.inject(InterviewsFeatures);
    const done = s.load();
    http.expectOne((r) => r.url.endsWith('/recruiting/interviews')).flush(null, { status: 404, statusText: 'Not Found' });
    await done;
    expect(s.moduleOn()).toBe(false);
  });
});
