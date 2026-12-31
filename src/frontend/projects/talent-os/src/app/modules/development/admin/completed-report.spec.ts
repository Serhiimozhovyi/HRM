import { HttpErrorResponse, HttpHeaders, HttpResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { DevelopmentService } from 'api';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../../testing/test-providers';
import { CompletedReport } from './completed-report';

describe('Звіт «Пройдене навчання»', () => {
  const api = { getLearningCompletionReport: vi.fn(), exportLearningCompletions$Response: vi.fn() };

  async function mount() {
    TestBed.configureTestingModule({
      providers: [provideRouter([]), provideTestI18n(), provideFakeAuth(['development.assignment.manage']), { provide: DevelopmentService, useValue: api }],
    });
    const f = TestBed.createComponent(CompletedReport);
    await f.whenStable();
    return { f, el: f.nativeElement as HTMLElement };
  }

  it('підсумок і рядки за підприємством та напрямом; Excel — за тими самими датами', async () => {
    api.getLearningCompletionReport.mockReturnValue(of({
      from: '2026-01-01', to: '2026-12-31', people: 2, completions: 3, hours: 12.5,
      rows: [{ enterpriseId: 'e1', enterpriseName: 'Вигадане підприємство', direction: 'safety', people: 2, completions: 3, hours: 12.5 }],
    }));
    api.exportLearningCompletions$Response.mockReturnValue(of(new HttpResponse({ body: new Blob(['x']), headers: new HttpHeaders() })));
    URL.createObjectURL = () => 'blob:x';
    URL.revokeObjectURL = () => undefined;
    const { f, el } = await mount();
    expect(el.querySelector('[data-test="cr-total"]')!.textContent).toContain('Навчалися 2');
    expect(el.querySelector('[data-test="cr-table"]')!.textContent).toContain('Охорона праці');
    el.querySelector<HTMLElement>('[data-test="cr-export"]')!.click();
    await f.whenStable();
    expect(api.exportLearningCompletions$Response.mock.calls[0][0]).toEqual(api.getLearningCompletionReport.mock.calls[0][0]);
  });

  it('задовгий період: пояснення сервера замість порожньої сторінки', async () => {
    api.getLearningCompletionReport.mockReturnValue(throwError(() => new HttpErrorResponse({ status: 422, error: { code: 'range_invalid', title: 'Період — не довший за рік.' } })));
    const { el } = await mount();
    expect(el.querySelector('[data-test="cr-message"]')!.textContent).toContain('не довший за рік');
  });
});
