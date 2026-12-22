import { CdkDropList } from '@angular/cdk/drag-drop';
import { TestBed } from '@angular/core/testing';
import { By } from '@angular/platform-browser';
import { provideRouter } from '@angular/router';
import { BoardCardDto, BoardColumnDto, ShortlistRankDto, StageDto } from 'api';
import { provideTestI18n } from '../../../../testing/test-providers';
import { Board, cardScore, nextStage, visibleCards } from './board';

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

  it('перетягування на інший етап просить перехід, у межах етапу — ні', async () => {
    const f = render();
    await f.whenStable();
    const moves: unknown[] = [];
    f.componentInstance.move.subscribe((m) => moves.push(m));
    const lists = f.debugElement.queryAll(By.directive(CdkDropList)).map((d) => d.injector.get(CdkDropList));
    const item = { data: columns[0].cards[0] };
    lists[1].dropped.emit({ item, previousContainer: lists[1], container: lists[1] } as never);
    lists[2].dropped.emit({ item, previousContainer: lists[0], container: lists[2] } as never);
    expect(moves).toEqual([{ card: item.data, stage: 'offer' }]);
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
    expect(el.querySelector('[data-test="shortlisted"] ui-ai-badge')).not.toBeNull();
    expect(el.querySelector('[data-test="card-score"]')!.textContent).toContain('87');
    (el.querySelectorAll('[data-test="shortlist-toggle"]')[1] as HTMLButtonElement).click();
    expect(requests).toEqual([{ card: cols[0].cards[1], shortlisted: true }]);
    f.componentRef.setInput('onlyShortlist', true);
    await f.whenStable();
    expect(el.querySelectorAll('[data-test="card"]').length).toBe(1);
  });

  it('бал AI з рейтингу: позначка з тоном, фільтр «від 70» і сортування', async () => {
    const f = render();
    const ranks = new Map<string, ShortlistRankDto>([['a2', rank('a2', 82)], ['a1', rank('a1', 40)]]);
    f.componentRef.setInput('ranks', ranks);
    f.componentRef.setInput('sortByScore', true);
    await f.whenStable();
    const el: HTMLElement = f.nativeElement;
    const names = () => [...el.querySelectorAll('[data-test="card-open"]')].map((a) => a.textContent?.trim());
    expect(names()).toEqual(['Марко Гуменюк', 'Олександр Щербина']);
    expect(el.querySelector('[data-test="card-score"]')!.className).toContain('t-ok');
    f.componentRef.setInput('minScore', 70);
    await f.whenStable();
    expect(names()).toEqual(['Марко Гуменюк']);
  });

  it('F-101: на картці «AI 0», «ще не оцінено» після рейтингу, «оцінка недоступна» при збої рейтингу', async () => {
    const f = render();
    const rank = { applicationId: 'a1', score: 0 } as ShortlistRankDto;
    f.componentRef.setInput('ranks', new Map([['a1', rank]]));
    await f.whenStable();
    const el: HTMLElement = f.nativeElement;
    const cards = el.querySelectorAll('[data-test="card"]');
    expect(cards[0].querySelector('[data-test="card-score"]')!.textContent).toContain('AI 0');
    expect(cards[1].querySelector('[data-test="card-score-none"]')!.textContent).toContain('ще не оцінено');
    f.componentRef.setInput('ranks', new Map());
    f.componentRef.setInput('rankError', true);
    await f.whenStable();
    expect(el.querySelectorAll('[data-test="card-score-error"]').length).toBe(2);
    expect(el.querySelector('[data-test="card-score-error"]')!.textContent).toContain('оцінка недоступна');
  });

  it('клік по імені відкриває швидку картку, Ctrl-клік лишає посилання', async () => {
    const f = render();
    await f.whenStable();
    const opened: string[] = [];
    f.componentInstance.open.subscribe((c) => opened.push(c.applicationId));
    const link = (f.nativeElement as HTMLElement).querySelector<HTMLAnchorElement>('[data-test="card-open"]')!;
    const plain = new MouseEvent('click', { bubbles: true, cancelable: true, button: 0 });
    link.dispatchEvent(plain);
    expect(plain.defaultPrevented).toBe(true);
    const ctrl = new MouseEvent('click', { bubbles: true, cancelable: true, button: 0, ctrlKey: true });
    link.dispatchEvent(ctrl);
    expect(opened).toEqual(['a1']);
  });
});

const rank = (applicationId: string, score: number): ShortlistRankDto =>
  ({ applicationId, candidateId: applicationId, candidateName: '', decision: null, explanation: '', fit: score >= 70 ? 'strong' : 'weak', gaps: [], score, shortlisted: false, stage: 'received', strengths: [] });

describe('visibleCards / cardScore', () => {
  const c = (id: string, aiScore: number | null = null, shortlisted = false): BoardCardDto =>
    ({ applicationId: id, candidateId: id, candidateName: id, isOverdue: false, status: 'active', slaDueAt: null, stageEnteredAt: '2026-12-01T00:00:00Z', aiScore, shortlisted });

  it('бал береться з рейтингу, інакше з найму; без балу — у кінці сортування', () => {
    const ranks = new Map([['x', rank('x', 55)]]);
    expect(cardScore(c('x', 90), ranks)).toBe(55);
    expect(cardScore(c('y', 90), ranks)).toBe(90);
    expect(cardScore(c('z'), ranks)).toBeNull();
    const out = visibleCards([c('z'), c('y', 90), c('x')], ranks, { sortByScore: true }).map((v) => v.applicationId);
    expect(out).toEqual(['y', 'x', 'z']);
    expect(visibleCards([c('z'), c('y', 90, true)], ranks, { onlyShortlist: true, minScore: 50 }).map((v) => v.applicationId)).toEqual(['y']);
  });
});
