import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { MaterialDto, PsychologyService } from 'api';
import { UiToastService } from 'ui';
import { Subject, of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { PsychMaterials } from './psych-materials';

const base: MaterialDto = {
  id: 'm1', kind: 'exercise', topicCode: 'stress', topic: 'Стрес', title: 'Дихальна вправа', summary: null, body: 'Вдих', link: null, fileName: null,
  status: 'draft', publishedAt: null, updatedAt: '2026-12-20T08:00:00Z', version: 7,
};
const items: MaterialDto[] = [base, { ...base, id: 'm2', title: 'Пам\'ятка', status: 'published' }, { ...base, id: 'm3', title: 'Старе', status: 'archived' }];

describe('PsychMaterials', () => {
  async function setup(over: Record<string, unknown> = {}) {
    const api = {
      listPsychMaterials: vi.fn(() => of(items)), listPsychTopics: vi.fn(() => of([{ code: 'stress', title: 'Стрес', active: true }, { code: 'old', title: 'Стара тема', active: false }])),
      publishPsychMaterial: vi.fn(() => of(base)), archivePsychMaterial: vi.fn(() => of(base)), createPsychMaterial: vi.fn(() => of(base)),
      updatePsychMaterial: vi.fn(() => of({ ...base, version: 8 })), uploadPsychMaterialFile: vi.fn(() => of({ ...base, version: 8, fileName: 'a.pdf' })), ...over,
    };
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), provideFakeAuth(['psych.workspace']), provideRouter([]),
        { provide: UiToastService, useValue: { success: vi.fn(), error: vi.fn() } }, { provide: PsychologyService, useValue: api }],
    });
    const fixture = TestBed.createComponent(PsychMaterials);
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    const q = (s: string) => document.querySelector(`[data-test="${s}"]`) as HTMLElement | null;
    const settle = async () => { fixture.detectChanges(); await fixture.whenStable(); };
    const click = async (s: string) => { q(s)!.click(); await settle(); };
    const type = async (s: string, v: string) => {
      const c = q(s) as HTMLInputElement; c.value = v; c.dispatchEvent(new Event(c.tagName === 'SELECT' ? 'change' : 'input')); await settle();
    };
    return { api, el, q, click, type, settle };
  }

  it('дії залежать від стану; архів лише після підтвердження', async () => {
    const { api, el, click } = await setup();
    const rows = [...el.querySelectorAll('[data-test="material"]')];
    const has = (i: number, s: string) => rows[i].querySelector(`[data-test="${s}"]`) !== null;
    expect([has(0, 'edit'), has(0, 'publish'), has(1, 'publish'), has(1, 'archive'), has(2, 'edit'), has(2, 'archive'), has(2, 'publish')])
      .toEqual([true, true, false, true, false, false, true]);
    await click('publish');
    expect(api.publishPsychMaterial).toHaveBeenCalledWith({ id: 'm1' });
    await click('archive');
    expect(api.archivePsychMaterial).not.toHaveBeenCalled();
    await click('archive-confirm');
    expect(api.archivePsychMaterial).toHaveBeenCalledWith({ id: 'm1' });
  });

  it('новий матеріал: перевірка полів, без подвійного збереження, порожнє йде як null', async () => {
    const pending = new Subject<MaterialDto>();
    const { api, q, click, type } = await setup({ createPsychMaterial: vi.fn(() => pending) });
    await click('add');
    await click('m-save');
    expect(api.createPsychMaterial).not.toHaveBeenCalled();
    expect([...(q('m-topic') as HTMLSelectElement).options].map((o) => o.value)).toEqual(['', 'stress']);
    await type('m-title', ' Вправа ');
    await type('m-topic', 'stress');
    await type('m-link', 'http://x.test');
    await click('m-save');
    expect(api.createPsychMaterial).not.toHaveBeenCalled();
    await type('m-link', 'https://x.test');
    await click('m-save');
    await click('m-save');
    expect(api.createPsychMaterial).toHaveBeenCalledTimes(1);
    expect(api.createPsychMaterial).toHaveBeenCalledWith({
      body: { title: 'Вправа', kind: 'recommendation', topicCode: 'stress', summary: null, body: null, link: 'https://x.test', version: null },
    });
  });

  it('файл не пройшов: повторне збереження змінює вже створений матеріал, а не створює другий', async () => {
    const upload = vi.fn(() => throwError(() => new HttpErrorResponse({ status: 415 })));
    const { api, q, click, type } = await setup({ uploadPsychMaterialFile: upload });
    await click('add');
    await type('m-title', 'Вправа');
    await type('m-topic', 'stress');
    Object.defineProperty(q('m-file'), 'files', { value: [new File(['x'], 'a.pdf')] });
    q('m-file')!.dispatchEvent(new Event('change'));
    await click('m-save');
    expect(q('m-save')).not.toBeNull();
    upload.mockImplementation((() => of({ ...base, version: 9 })) as never);
    await click('m-save');
    expect(api.createPsychMaterial).toHaveBeenCalledTimes(1);
    // Файл пішов першим, тож поля зберігаються вже з новою версією.
    expect(api.updatePsychMaterial).toHaveBeenCalledWith({ id: 'm1', body: expect.objectContaining({ version: 9 }) });
    expect(q('m-save')).toBeNull();
  });

  it('вимкнена бібліотека (404) має пояснення', async () => {
    const { q } = await setup({ listPsychMaterials: () => throwError(() => new HttpErrorResponse({ status: 404 })) });
    expect(q('materials-off')).not.toBeNull();
    expect(q('add')).toBeNull();
  });
});
