import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { BoardColumnDto, StageDto } from 'api';
import { provideTestI18n } from '../../../../testing/test-providers';
import { Board, nextStage } from './board';

const stage = (code: string, sortOrder: number, extra: Partial<StageDto> = {}): StageDto =>
  ({ code, name: `Етап ${code}`, sortOrder, slaDays: 2, hasLetter: true, isTerminal: false, notifyManager: false, ...extra });

const STAGES = [
  stage('received', 1), stage('screening', 2), stage('offer', 3),
  stage('hired', 4, { isTerminal: true }), stage('rejected', 5, { isTerminal: true }),
];
const NOW = Date.parse('2026-12-09T12:00:00Z');

describe('nextStage', () => {
  it('повертає наступний етап і пропускає відмову', () => {
    expect(nextStage(STAGES, 'received')?.code).toBe('screening');
    expect(nextStage(STAGES, 'offer')?.code).toBe('hired');
    expect(nextStage(STAGES, 'hired')).toBeNull();
  });
});

describe('Board', () => {
  const columns: BoardColumnDto[] = [
    { stage: STAGES[0], cards: [
      { applicationId: 'a1', candidateId: 'c1', candidateName: 'Олександр Щербина', isOverdue: true, status: 'active',
        slaDueAt: '2026-12-08T12:00:00Z', stageEnteredAt: '2026-12-06T12:00:00Z' },
      { applicationId: 'a2', candidateId: 'c2', candidateName: 'Марко Гуменюк', isOverdue: false, status: 'active',
        slaDueAt: '2026-12-09T20:00:00Z', stageEnteredAt: '2026-12-08T12:00:00Z' },
    ] },
    { stage: STAGES[1], cards: [] },
    { stage: STAGES[2], cards: [] },
  ];

  function render(canMove = true) {
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n()] });
    const f = TestBed.createComponent(Board);
    f.componentRef.setInput('columns', columns);
    f.componentRef.setInput('stages', STAGES);
    f.componentRef.setInput('canMove', canMove);
    f.componentRef.setInput('now', NOW);
    return f;
  }

  it('малює колонку на етап, картки та SLA-позначки', async () => {
    const f = render();
    await f.whenStable();
    const el: HTMLElement = f.nativeElement;
    expect(el.querySelectorAll('section.col').length).toBe(3);
    expect(el.querySelector('[data-stage="received"] header')?.textContent).toContain('Етап received');
    const cards = el.querySelectorAll('[data-test="card"]');
    expect(cards.length).toBe(2);
    expect(cards[0].classList).toContain('late');
    expect(cards[0].querySelector('ui-status-badge')?.className).toContain('tone-bad');
    expect(cards[1].classList).toContain('soon');
    expect(cards[1].querySelector('ui-status-badge')?.className).toContain('tone-warn');
  });

  it('кнопка «Далі» просить перехід на наступний етап', async () => {
    const f = render();
    const moves: unknown[] = [];
    f.componentInstance.move.subscribe((m) => moves.push(m));
    await f.whenStable();
    (f.nativeElement.querySelector('[data-test="next"]') as HTMLButtonElement).click();
    expect(moves).toEqual([{ card: columns[0].cards[0], stage: 'screening' }]);
  });

  it('без права переміщення кнопок немає', async () => {
    const f = render(false);
    await f.whenStable();
    expect((f.nativeElement as HTMLElement).querySelector('[data-test="next"]')).toBeNull();
  });

  it('short list: позначка на картці, фільтр «лише short list», ручне перемикання без AI', async () => {
    const cols: BoardColumnDto[] = [{ stage: STAGES[0], cards: [
      { ...columns[0].cards[0], shortlisted: true, shortlistSource: 'ai', aiScore: 87 },
      columns[0].cards[1],
    ] }];
    TestBed.configureTestingModule({ providers: [provideRouter([]), provideTestI18n()] });
    const f = TestBed.createComponent(Board);
    f.componentRef.setInput('columns', cols);
    f.componentRef.setInput('stages', STAGES);
    f.componentRef.setInput('canShortlist', true);
    f.componentRef.setInput('now', NOW);
    const requests: unknown[] = [];
    f.componentInstance.shortlist.subscribe((r) => requests.push(r));
    await f.whenStable();
    const el: HTMLElement = f.nativeElement;
    expect(el.querySelectorAll('[data-test="card"]').length).toBe(2);
    expect(el.querySelector('[data-test="shortlisted"] ui-ai-badge')!.textContent).toContain('87');
    (el.querySelectorAll('[data-test="shortlist-toggle"]')[1] as HTMLButtonElement).click();
    expect(requests).toEqual([{ card: cols[0].cards[1], shortlisted: true }]);
    f.componentRef.setInput('onlyShortlist', true);
    await f.whenStable();
    expect(el.querySelectorAll('[data-test="card"]').length).toBe(1);
  });
});
