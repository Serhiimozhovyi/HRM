import { TestBed } from '@angular/core/testing';
import { Router } from '@angular/router';
import { provideFakeAuth } from '../../testing/test-providers';
import { Workspace, isPrivate, recordKind } from './workspace';

const id = (n: number) => `00000000-0000-4000-8000-00000000000${n}`;
const vac = (n: number) => `/recruiting/vacancies/${id(n)}`;

function setup(name = 'Тест') {
  const router = { url: '/', navigateByUrl: vi.fn() };
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({ providers: [provideFakeAuth([], name), { provide: Router, useValue: router }] });
  return { ws: TestBed.inject(Workspace), router };
}

describe('Workspace', () => {
  beforeEach(() => sessionStorage.clear());

  it('картка стає вкладкою один раз, а назва потрапляє в «Недавнє»', () => {
    const { ws } = setup();
    ws.visited(vac(1));
    ws.visited(`${vac(1)}?tab=team`);
    ws.titled(vac(1), 'Агроном');
    expect(ws.tabs()).toHaveLength(1);
    expect(ws.tabs()[0]).toMatchObject({ title: 'Агроном', url: `${vac(1)}?tab=team` });
    expect(ws.recent()[0].title).toBe('Агроном');
  });

  it('не більше восьми вкладок: найстаріша закривається', () => {
    const { ws } = setup();
    for (let i = 0; i < 9; i++) ws.visited(vac(i));
    expect(ws.tabs()).toHaveLength(8);
    expect(ws.tabs()[0].path).toBe(vac(1));
  });

  it('закриття відкритої картки веде на сусідню, а останньої — у список із тими самими фільтрами', () => {
    const { ws, router } = setup();
    ws.visited('/recruiting/vacancies?status=open');
    ws.visited(vac(1));
    ws.visited(vac(2));
    ws.close(vac(2));
    expect(router.navigateByUrl).toHaveBeenLastCalledWith(vac(1));
    ws.visited(vac(1));
    ws.close(vac(1));
    expect(router.navigateByUrl).toHaveBeenLastCalledWith('/recruiting/vacancies?status=open');
  });

  it('психслужба, військовий облік, ветерани, «Підтримка» й кадровий резерв не потрапляють ні у вкладки, ні в сховище', () => {
    const { ws } = setup();
    for (const p of ['/psych/consultations', '/military', '/veterans', '/care', '/development/reserve/key-positions']) {
      expect(recordKind(`${p}/${id(1)}`)).toBeNull();
      expect(isPrivate(`${p}/${id(1)}`)).toBe(true);
      ws.visited(`${p}/${id(1)}`);
      ws.titled(`${p}/${id(1)}`, 'Прізвище');
    }
    expect(ws.tabs()).toEqual([]);
    expect(ws.recent()).toEqual([]);
    expect(sessionStorage.getItem('hrm.workspace') ?? '').not.toContain('Прізвище');
  });

  it('інший користувач не бачить чужих вкладок; вихід стирає все', () => {
    const a = setup('Перший').ws;
    a.visited(vac(1));
    a.titled(vac(1), 'Агроном');
    expect(setup('Перший').ws.tabs()).toHaveLength(1);
    expect(setup('Другий').ws.tabs()).toEqual([]);
    const again = setup('Перший').ws;
    again.clear();
    expect(sessionStorage.getItem('hrm.workspace')).toBeNull();
  });
});
