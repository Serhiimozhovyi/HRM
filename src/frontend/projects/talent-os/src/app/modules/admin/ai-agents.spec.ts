import { TestBed } from '@angular/core/testing';
import { AiTasksService } from 'api';
import { of } from 'rxjs';
import { provideFakeAuth, provideTestI18n } from '../../../testing/test-providers';
import { AiAgents } from './ai-agents';

const client = { id: 'k1', name: 'agent-1', tokenPrefix: 'hrmak_ab', allowedTypes: ['recruiting.shortlist'], createdAt: '2026-12-09T10:00:00Z', expiresAt: '2027-03-09T10:00:00Z', lastUsedAt: null, revokedAt: null, hasWebhookSecret: false, webhookUrl: null };

describe('AiAgents (адмінка)', () => {
  const api = {
    listAgentClients: vi.fn(), createAgentClient: vi.fn(), revokeAgentClient: vi.fn(),
    listAiAdminTasks: vi.fn(), listAiToolCalls: vi.fn(), getAiLegalGate: vi.fn(),
  };
  function setup(perms = ['ai.agent-client.manage', 'ai.task.read', 'ai.tool-log.read', 'settings.toggle.read']) {
    api.listAgentClients.mockReset().mockReturnValue(of([client]));
    api.createAgentClient.mockReset().mockReturnValue(of({ client: { ...client, id: 'k2', name: 'new' }, token: 'hrmak_SECRET_TOKEN_VALUE', webhookSecret: null }));
    api.revokeAgentClient.mockReset().mockReturnValue(of({}));
    api.listAiAdminTasks.mockReset().mockReturnValue(of([{ id: 't1', type: 'recruiting.shortlist', status: 'failed', subjectType: 'vacancy', attempts: 3, maxAttempts: 3, createdAt: '2026-12-09T10:00:00Z', claimedAt: null, finishedAt: '2026-12-09T11:00:00Z', deadlineAt: '2026-12-09T12:00:00Z', departmentId: null, errorCode: 'lease_expired' }]));
    api.listAiToolCalls.mockReset().mockReturnValue(of([{ id: 'x1', at: '2026-12-09T10:00:00Z', clientId: 'k1', taskId: 't1', endpoint: 'mcp:get_task_input', outcome: 'denied', durationMs: 12, ip: '127.0.0.1' }]));
    api.getAiLegalGate.mockReset().mockReturnValue(of({ required: true, open: false, approved: false, approvalRef: null, approvedOn: null, types: [{ type: 'recruiting.shortlist', featureKey: 'recruiting.ai.shortlist' }] }));
    TestBed.configureTestingModule({ providers: [provideTestI18n(), provideFakeAuth(perms), { provide: AiTasksService, useValue: api }] });
    const f = TestBed.createComponent(AiAgents);
    return { f, el: f.nativeElement as HTMLElement };
  }
  const click = (e: Element | null) => (e as HTMLButtonElement).click();

  it('показує агентів і статус юридичного замка (лише перегляд, без кнопок керування)', async () => {
    const { f, el } = setup();
    await f.whenStable();
    expect(el.textContent).toContain('agent-1');
    expect(el.textContent).toContain('hrmak_ab');
    expect(el.querySelector('[data-test="gate-state"]')!.textContent).toContain('не затверджено');
    expect(el.querySelector('[data-test="legal-gate"] button')).toBeNull();
  });

  it('створення: токен показується один раз у діалозі й не лишається в списку', async () => {
    const { f, el } = setup();
    await f.whenStable();
    const name = el.querySelector('[data-test="agent-name"]') as HTMLInputElement;
    name.value = 'new'; name.dispatchEvent(new Event('input'));
    click(el.querySelector('[data-test="type-recruiting.shortlist"]'));
    await f.whenStable();
    click(el.querySelector('[data-test="agent-create"]'));
    expect(api.createAgentClient.mock.calls[0][0].body).toMatchObject({ name: 'new', allowedTypes: ['recruiting.shortlist'], expiresInDays: 90 });
    await f.whenStable();
    expect(el.querySelector('[data-test="agent-token"]')!.textContent).toBe('hrmak_SECRET_TOKEN_VALUE');
    click(el.querySelector('[data-test="token-close"]'));
    await f.whenStable();
    expect(el.querySelector('[data-test="agent-token"]')).toBeNull();
    expect(el.textContent).not.toContain('SECRET_TOKEN_VALUE');
    expect(el.textContent).toContain('new');
  });

  it('відкликання з підтвердженням', async () => {
    const { f, el } = setup();
    await f.whenStable();
    click(el.querySelector('[data-test="agent-revoke"]'));
    await f.whenStable();
    click(el.querySelector('[data-test="revoke-confirm"]'));
    expect(api.revokeAgentClient).toHaveBeenCalledWith({ id: 'k1' });
  });

  it('вкладки черги задач і журналу викликів', async () => {
    const { f, el } = setup();
    await f.whenStable();
    click(el.querySelector('[data-test="tab-tasks"]'));
    await f.whenStable();
    expect(el.textContent).toContain('lease_expired');
    expect(el.textContent).toContain('3 / 3');
    click(el.querySelector('[data-test="tab-calls"]'));
    await f.whenStable();
    expect(el.textContent).toContain('mcp:get_task_input');
    expect(el.textContent).toContain('denied');
  });

  it('без дозволів на чергу й журнал вкладок немає; без права на тогли блока замка немає', async () => {
    const { f, el } = setup(['ai.agent-client.manage']);
    await f.whenStable();
    expect(el.querySelector('[data-test="tab-tasks"]')).toBeNull();
    expect(el.querySelector('[data-test="tab-calls"]')).toBeNull();
    expect(el.querySelector('[data-test="legal-gate"]')).toBeNull();
    expect(api.getAiLegalGate).not.toHaveBeenCalled();
  });
});
