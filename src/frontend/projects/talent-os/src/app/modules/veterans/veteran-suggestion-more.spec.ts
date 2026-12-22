import { TestBed } from '@angular/core/testing';
import { VeteransService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { VeteranSuggestionMore } from './veteran-suggestion-more';

describe('VeteranSuggestionMore', () => {
  async function mount(perms: string[]) {
    const api = {
      readVeteranSuggestionPerson: vi.fn(() => of({ fullName: 'Тестенко Тест', departmentName: 'Тестовий', positionName: null, workEmail: null })), dismissVeteranSuggestion: vi.fn(() => of({})),
    };
    TestBed.configureTestingModule({ providers: [provideTestI18n(), provideFakeAuth(perms), { provide: VeteransService, useValue: api }] });
    const f = TestBed.createComponent(VeteranSuggestionMore);
    f.componentRef.setInput('suggestionId', 's1');
    await f.whenStable();
    const $ = (t: string) => (f.nativeElement as HTMLElement).querySelector<HTMLElement>(`[data-test="${t}"]`);
    return { f, api, $, click: async (t: string) => { $(t)!.click(); await f.whenStable(); } };
  }

  it("ім'я — лише на кнопку з правом, і зникає з переходом до іншої пропозиції", async () => {
    const { f, api, $, click } = await mount(['veterans.case.reveal']);
    expect(api.readVeteranSuggestionPerson).not.toHaveBeenCalled();
    await click('suggestion-reveal');
    expect($('suggestion-person')!.textContent).toContain('Тестенко');
    f.componentRef.setInput('suggestionId', 's2');
    await f.whenStable();
    expect($('suggestion-person')).toBeNull();
    expect(api.readVeteranSuggestionPerson).toHaveBeenCalledTimes(1);
  });

  it('відхилення — з причиною; без права ім\'я не відкрити', async () => {
    const { f, api, $, click } = await mount([]);
    const done = vi.fn();
    f.componentInstance.dismissed.subscribe(done);
    expect($('suggestion-reveal')).toBeNull();
    await click('suggestion-dismiss');
    expect(($('dismiss-confirm') as HTMLButtonElement).disabled).toBe(true);
    const s = $('dismiss-reason') as HTMLSelectElement;
    s.value = 'declined';
    s.dispatchEvent(new Event('change'));
    await f.whenStable();
    await click('dismiss-confirm');
    expect(api.dismissVeteranSuggestion).toHaveBeenCalledWith({ id: 's1', body: { reason: 'declined' } }, expect.anything());
    expect(done).toHaveBeenCalled();
  });
});
