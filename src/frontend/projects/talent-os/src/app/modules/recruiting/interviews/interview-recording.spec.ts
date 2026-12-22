import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { InterviewDto, InterviewRecordingDto } from 'api';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { InterviewRecording, RECORDING_MAX_BYTES } from './interview-recording';
import { InterviewRows } from './interview-rows';

const interview = (over: Partial<InterviewDto> = {}): InterviewDto => ({
  id: 'i1', applicationId: 'a1', candidateId: 'c1', candidateName: 'Тест Кандидат', vacancyId: 'v1', vacancyTitle: 'Агроном', departmentName: 'Полтава',
  kind: 'hr', format: 'online', place: null, note: null, startsAt: '2026-12-21T08:00:00Z', endsAt: '2026-12-21T09:00:00Z', status: 'done', cancelReason: null,
  participants: [], notifyCandidate: true, canManage: true, calendarStatus: null, recording: 'unasked', ...over,
}) as InterviewDto;
const recording = (over: Partial<InterviewRecordingDto> = {}): InterviewRecordingDto => ({
  interviewId: 'i1', consent: 'given', consentOn: '2026-12-21', consentMethod: 'verbal', consentByName: 'Олена', fileId: null, fileName: null, fileSize: null, fileSource: null,
  hasTranscript: false, deleteOn: null, erasePending: false, eraseReason: null, erasedAt: null, canManage: true, canAdd: true, canFetch: false,
  review: { status: null, taskId: null, errorCode: null, model: null, finishedAt: null } as unknown as InterviewRecordingDto['review'], ...over,
});
const none = { consent: null, consentOn: null, consentMethod: null, consentByName: null, canAdd: false };

describe('interview recording', () => {
  let http: HttpTestingController;
  const path = '/interviews/i1/recording';

  function open(rec: InterviewRecordingDto, ai = 'available'): ComponentFixture<InterviewRecording> {
    TestBed.configureTestingModule({
      providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]), provideTestI18n(), provideFakeAuth(['recruiting.candidate.read', 'recruiting.ai.request'])],
    });
    http = TestBed.inject(HttpTestingController);
    const f = TestBed.createComponent(InterviewRecording);
    f.componentRef.setInput('interview', interview());
    f.detectChanges();
    http.expectOne((r) => r.url.endsWith('/ai/availability')).flush({ types: [{ type: 'recruiting.interview-review', subjectType: 'interview', status: ai }] });
    http.expectOne((r) => r.method === 'GET' && r.url.endsWith(path)).flush(rec);
    f.detectChanges();
    return f;
  }
  const q = <E extends HTMLElement>(f: ComponentFixture<unknown>, name: string) => (f.nativeElement as HTMLElement).querySelector<E>(`[data-test="${name}"]`);
  const pick = (f: ComponentFixture<unknown>, file: { name: string; size: number }) => {
    const input = q<HTMLInputElement>(f, 'rec-input')!;
    Object.defineProperty(input, 'files', { value: [file], configurable: true });
    input.dispatchEvent(new Event('change'));
    f.detectChanges();
  };

  it('без згоди додати нічого не можна, відмова зберігається без способу', () => {
    const f = open(recording(none));
    expect(q(f, 'rec-file')).toBeNull();
    q<HTMLInputElement>(f, 'consent-refused')!.click();
    f.detectChanges();
    expect(q(f, 'consent-method')).toBeNull();
    f.nativeElement.querySelector('form').dispatchEvent(new Event('submit'));
    const put = http.expectOne((r) => r.method === 'PUT' && r.url.endsWith(path + '/consent'));
    expect(put.request.body).toMatchObject({ consent: 'refused', method: null });
    put.flush(recording({ consent: 'refused', consentMethod: null, canAdd: false }));
    f.detectChanges();
    expect(q(f, 'rec-consent')!.textContent).toContain('Відмова');
    expect(q(f, 'rec-file')).toBeNull();
  });

  it('файл: чужий тип і завеликий не надсилаються, придатний надсилається', () => {
    const f = open(recording());
    pick(f, { name: 'talk.exe', size: 10 });
    expect(q(f, 'rec-file-problem')!.textContent).toContain('не підходить');
    pick(f, { name: 'talk.mp3', size: RECORDING_MAX_BYTES + 1 });
    expect(q(f, 'rec-file-problem')!.textContent).toContain('60 МБ');
    http.expectNone((r) => r.method === 'POST');
    pick(f, new File(['x'], 'talk.MP3'));
    expect(q(f, 'rec-file-problem')).toBeNull();
    http.expectOne((r) => r.method === 'POST' && r.url.endsWith(path)).flush(recording({ fileId: 'f1', fileName: 'talk.MP3', fileSize: 1048576, fileSource: 'upload' }));
    f.detectChanges();
    expect(q(f, 'rec-file')!.textContent).toContain('1,0 МБ, завантажено вручну');
  });

  it('відкликання згоди за наявного запису питає підтвердження', () => {
    const f = open(recording({ fileId: 'f1', fileName: 'talk.mp3', fileSource: 'upload' }));
    q<HTMLButtonElement>(f, 'consent-change')!.click();
    f.detectChanges();
    f.nativeElement.querySelector('form').dispatchEvent(new Event('submit'));
    f.detectChanges();
    http.expectNone((r) => r.method === 'PUT');
    q<HTMLButtonElement>(f, 'rec-confirm')!.click();
    const put = http.expectOne((r) => r.method === 'PUT');
    expect(put.request.body.consent).toBe('withdrawn');
    put.flush(recording({ consent: 'withdrawn', erasePending: true, canAdd: false }));
    f.detectChanges();
    expect(q(f, 'rec-erasing')).not.toBeNull();
    expect(q(f, 'consent-change')).toBeNull();
  });

  it('огляд AI показує вимоги зі станом, а учасник без права керувати лише читає', () => {
    const f = open(recording({ hasTranscript: true, canManage: false, canAdd: false, review: { status: 'completed' } as InterviewRecordingDto['review'] }), 'disabled');
    http.expectOne((r) => r.url.endsWith(path + '/content')).flush({
      transcript: 'Текст розмови', review: { summary: 'Підсумок', points: [{ requirement: 'Досвід', match: 'partial', evidence: 'Два роки' }], strengths: ['Спокій'], concerns: [], followUpQuestions: [] },
    });
    f.detectChanges();
    expect(q(f, 'transcript')!.textContent).toBe('Текст розмови');
    expect(q(f, 'review')!.textContent).toContain('Частково');
    expect(q(f, 'review')!.querySelectorAll('h4').length).toBe(1);
    for (const x of ['consent-change', 'transcript-edit', 'review-start', 'rec-delete']) expect(q(f, x), x).toBeNull();
  });

  it('функцію вимкнули: з екрана зникає все прочитане', () => {
    const f = open(recording({ fileId: 'f1', fileName: 'talk.mp3', fileSource: 'upload' }));
    q<HTMLButtonElement>(f, 'rec-delete')!.click();
    f.detectChanges();
    q<HTMLButtonElement>(f, 'rec-confirm')!.click();
    http.expectOne((r) => r.method === 'DELETE').flush(null, { status: 404, statusText: 'Not Found' });
    http.expectOne((r) => r.method === 'GET' && r.url.endsWith(path)).flush(null, { status: 404, statusText: 'Not Found' });
    f.detectChanges();
    expect(q(f, 'rec-error')).not.toBeNull();
    expect(q(f, 'rec-file')).toBeNull();
  });

  it('кнопка в списку: лише коли функцію ввімкнено й є що робити', () => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideRouter([]), provideTestI18n(), provideFakeAuth([])] });
    const f = TestBed.createComponent(InterviewRows);
    f.componentRef.setInput('items', [
      interview({ id: 'on' }), interview({ id: 'off', recording: null }), interview({ id: 'ready', canManage: false, recording: 'ready' }),
      interview({ id: 'nothing', canManage: false }), interview({ id: 'cancelled', status: 'cancelled' }),
    ]);
    f.detectChanges();
    const has = (id: string) => !!(f.nativeElement as HTMLElement).querySelector(`[data-test="interview-${id}"] [data-test="recording"]`);
    expect(['on', 'off', 'ready', 'nothing', 'cancelled'].map(has)).toEqual([true, false, true, false, false]);
  });
});
