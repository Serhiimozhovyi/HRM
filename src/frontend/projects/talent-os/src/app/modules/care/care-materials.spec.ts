import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { Router, provideRouter } from '@angular/router';
import { PsychologyService, PublishedMaterialDto } from 'api';
import { UiToastService } from 'ui';
import { of, throwError } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { CareMaterials } from './care-materials';

const base: PublishedMaterialDto = {
  id: 'm1', kind: 'exercise', topicCode: 'stress', topic: 'Стрес', title: 'Дихальна вправа', summary: 'Три хвилини', body: 'Вдих і видих', link: null,
  fileName: null, publishedAt: '2026-12-20T08:00:00Z',
};
const items = [base, { ...base, id: 'm2', kind: 'video', topicCode: 'sleep', topic: 'Сон', title: 'Відео про сон', body: null, link: 'https://video.example.test/1', fileName: 'son.pdf' }];

describe('CareMaterials', () => {
  async function setup(list: () => unknown = () => of(items)) {
    const api = {
      listMyPsychMaterials: vi.fn(list), listPsychStaffPublic: vi.fn(() => of([])),
      downloadMyPsychMaterialFile: vi.fn((): unknown => throwError(() => new HttpErrorResponse({ status: 404, error: { title: 'Не знайдено.' } }))),
    };
    const toast = { error: vi.fn(), success: vi.fn() };
    TestBed.configureTestingModule({
      providers: [provideTestI18n(), provideFakeAuth(['psych.booking.self']), provideRouter([]),
        { provide: UiToastService, useValue: toast }, { provide: PsychologyService, useValue: api }],
    });
    const fixture = TestBed.createComponent(CareMaterials);
    await fixture.whenStable();
    const el = fixture.nativeElement as HTMLElement;
    const settle = async () => { fixture.detectChanges(); await fixture.whenStable(); };
    return { el, api, toast, settle, click: async (s: string) => { (el.querySelector(`[data-test="${s}"]`) as HTMLElement).click(); await settle(); } };
  }

  it('пояснює, що читання не фіксується; текст розгортається без запитів', async () => {
    const { el, api, click } = await setup();
    expect(el.querySelector('[data-test="privacy-note"]')?.textContent).toContain('Ніхто не записує');
    expect(el.querySelector('[data-test="body"]')).toBeNull();
    await click('read');
    expect(el.querySelector('[data-test="body"]')?.textContent).toContain('Вдих і видих');
    expect(api.listMyPsychMaterials).toHaveBeenCalledTimes(1);
    expect(el.querySelector('[data-test="link"]')?.getAttribute('rel')).toContain('noreferrer');
  });

  it('тема фільтрує список, але не потрапляє в адресу', async () => {
    const { el, settle } = await setup();
    const navigate = vi.spyOn(TestBed.inject(Router), 'navigate');
    const select = el.querySelector('[data-test="topic"]') as HTMLSelectElement;
    select.value = 'sleep';
    select.dispatchEvent(new Event('change'));
    await settle();
    expect(el.querySelectorAll('[data-test="material"]').length).toBe(1);
    expect(el.textContent).toContain('Відео про сон');
    expect(navigate).not.toHaveBeenCalled();
  });

  it('файл запитується з id у тілі; помилка показується', async () => {
    const { api, toast, click } = await setup();
    await click('download');
    expect(api.downloadMyPsychMaterialFile.mock.calls[0]).toEqual([{ body: { materialId: 'm2' } }, expect.anything()]);
    await vi.waitFor(() => expect(toast.error).toHaveBeenCalledWith('Не знайдено.'));
  });

  it('404 пояснює, що вимкнено; інша помилка дає повторити; порожній список має пояснення', async () => {
    expect((await setup(() => throwError(() => new HttpErrorResponse({ status: 404 })))).el.querySelector('[data-test="materials-off"]')).not.toBeNull();
    TestBed.resetTestingModule();
    expect((await setup(() => throwError(() => new HttpErrorResponse({ status: 500 })))).el.querySelector('[data-test="materials-failed"]')).not.toBeNull();
    TestBed.resetTestingModule();
    expect((await setup(() => of([]))).el.textContent).toContain('Матеріалів ще немає');
  });
});
