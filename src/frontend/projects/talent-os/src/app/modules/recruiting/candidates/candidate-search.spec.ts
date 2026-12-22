import { TestBed } from '@angular/core/testing';
import { RecruitingService } from 'api';
import { of } from 'rxjs';
import { provideTestI18n } from '../../../../testing/test-providers';
import { CandidateSearch } from './candidate-search';

const person = (id: string, fullName: string) => ({ id, fullName, email: `${id}@example.test`, phones: [], city: null, sourceCode: 'x', createdAt: '' });

describe('CandidateSearch', () => {
  it('показує останніх, шукає під час набору, ховає виключеного й скидає вибір, якого вже немає в результатах', async () => {
    const list = vi.fn(({ search }: { search?: string }) => of({ items: search ? [person('b', 'Бондар')] : [person('a', 'Антоненко'), person('me', 'Я сам')], nextCursor: null }));
    TestBed.configureTestingModule({ providers: [provideTestI18n(), { provide: RecruitingService, useValue: { listCandidates: list } }] });
    const f = TestBed.createComponent(CandidateSearch);
    f.componentRef.setInput('label', 'Знайти');
    f.componentRef.setInput('exclude', 'me');
    const picks: (string | null)[] = [];
    f.componentInstance.picked.subscribe((v) => picks.push(v));
    await f.whenStable();
    const el: HTMLElement = f.nativeElement;
    expect(el.querySelectorAll('[data-test="pick-option"]').length).toBe(1);
    (el.querySelector('[data-test="pick-option"]') as HTMLInputElement).dispatchEvent(new Event('change'));

    const box = el.querySelector('[data-test="pick-search"]') as HTMLInputElement;
    box.value = 'Бон';
    box.dispatchEvent(new Event('input'));
    await new Promise((r) => setTimeout(r, 340));
    await f.whenStable();
    expect(list).toHaveBeenLastCalledWith({ search: 'Бон', limit: 20 });
    expect(el.textContent).toContain('Бондар');
    expect(picks).toEqual(['a', null]);
  });
});
