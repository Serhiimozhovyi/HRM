import { HttpErrorResponse } from '@angular/common/http';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { RecruitingService, StageSettingsDto } from 'api';
import { of, throwError } from 'rxjs';
import { UiToastService } from 'ui';
import { provideTestI18n } from '../../../../testing/test-providers';
import { StageSettings } from './stage-settings';

const stage = (code: string, extra: Partial<StageSettingsDto> = {}): StageSettingsDto => ({
  code, name: `Етап ${code}`, sortOrder: 1, slaDays: 3, isTerminal: false, hasLetter: false, letterAvailable: true, notifyManager: false,
  isActive: true, isSystem: true, canSwitchOff: false, activeCount: 0, version: 5, ...extra,
});
const STAGES = [stage('received'), stage('screening', { canSwitchOff: true, activeCount: 2 }), stage('custom_1', { canSwitchOff: true, isSystem: false }),
  stage('offer'), stage('hired', { isTerminal: true, letterAvailable: false, slaDays: null })];

async function mount(over: Record<string, unknown> = {}) {
  const api = {
    getStageSettings: vi.fn(() => of(STAGES)), createStage: vi.fn(() => of(STAGES)), updateStage: vi.fn(() => of(STAGES)),
    orderStages: vi.fn(() => of(STAGES)), switchStage: vi.fn(() => of(STAGES)), ...over,
  };
  const toast = { success: vi.fn(), error: vi.fn() };
  TestBed.configureTestingModule({
    providers: [provideTestI18n(), provideRouter([]), { provide: RecruitingService, useValue: api }, { provide: UiToastService, useValue: toast }],
  });
  const f = TestBed.createComponent(StageSettings);
  await f.whenStable();
  const el = f.nativeElement as HTMLElement;
  const click = async (selector: string) => { el.querySelector<HTMLButtonElement>(selector)!.click(); await f.whenStable(); };
  const submit = async () => { el.querySelector('form')!.dispatchEvent(new Event('submit')); await f.whenStable(); };
  return { f, el, api, toast, click, submit };
}

describe('StageSettings (БВ-10)', () => {
  it('переставляє етап і надсилає повний порядок без завершальних', async () => {
    const { api, el, click } = await mount();
    expect(el.querySelector<HTMLButtonElement>('[data-test="stage-screening"] [data-test="up"]')!.disabled).toBe(true);
    await click('[data-test="stage-screening"] [data-test="down"]');
    expect(api.orderStages).toHaveBeenCalledWith({ body: { codes: ['received', 'custom_1', 'screening', 'offer'] } }, expect.anything());
  });

  it('зберігає зміни етапу з його версією', async () => {
    const { api, el, click, submit } = await mount();
    await click('[data-test="stage-custom_1"] [data-test="edit"]');
    const name = el.querySelector<HTMLInputElement>('[data-test="name"]')!;
    name.value = ' Тестове завдання ';
    name.dispatchEvent(new Event('input'));
    await submit();
    expect(api.updateStage).toHaveBeenCalledWith(
      { code: 'custom_1', body: { name: 'Тестове завдання', slaDays: 3, hasLetter: false, notifyManager: false, version: 5 } }, expect.anything());
  });

  it('етап із кандидатами не дає вимкнути, порожній вимикає після підтвердження', async () => {
    const { api, el, click } = await mount();
    expect(el.querySelector('[data-test="stage-received"] [data-test="off"]')).toBeNull();
    await click('[data-test="stage-screening"] [data-test="off"]');
    expect(el.querySelector('[data-test="off-confirm"]')).toBeNull();
    await click('ui-dialog .x');
    await click('[data-test="stage-custom_1"] [data-test="off"]');
    await click('[data-test="off-confirm"]');
    expect(api.switchStage).toHaveBeenCalledWith({ code: 'custom_1', body: { isActive: false, version: 5 } }, expect.anything());
  });

  it('конфлікт версій: пояснення, закрита форма, свіжий перелік', async () => {
    const conflict = new HttpErrorResponse({ status: 409, error: { code: 'concurrency_conflict', title: 'x' } });
    const { api, el, toast, click, submit } = await mount({ updateStage: vi.fn(() => throwError(() => conflict)) });
    await click('[data-test="stage-custom_1"] [data-test="edit"]');
    await submit();
    expect(toast.error).toHaveBeenCalledWith(expect.stringContaining('хтось інший'));
    expect(el.querySelector('form')).toBeNull();
    expect(api.getStageSettings).toHaveBeenCalledTimes(2);
  });

  it('вимкнена функція: пояснення без кнопок', async () => {
    const { el } = await mount({ getStageSettings: () => throwError(() => new HttpErrorResponse({ status: 404 })) });
    expect(el.querySelector('table')).toBeNull();
    expect(el.querySelector('[data-test="add"]')).toBeNull();
    expect(el.querySelector('ui-empty-state')).not.toBeNull();
  });
});
