import { TranslocoService } from '@jsverse/transloco';
import { AdminDepartment } from '../admin/admin-common';

export const TRIGGERS = ['hire', 'transfer', 'manager', 'newcomer_mentor', 'reserve', 'mentor'] as const;
/** Події, після яких HRM лише пропонує навчання координатору: автоматичний курс розкрив би людині, що вона в резерві. */
export const proposesOnly = (trigger: string) => trigger === 'reserve' || trigger === 'mentor';

/** Те з правила, що потрібно для пояснення словами (і збережене правило, і чернетка форми). */
export interface RuleSense {
  trigger: string; target: string; targetTitle: string; kind: string; dueDays: number | string | null; departmentIds: readonly string[]; positionIds: readonly string[]; skipIfCompleted: boolean;
}

/** Правило одним абзацом: коли спрацьовує, для кого, що робить. Вид і строк діють лише для курсу: у програмі їх задано для кожного курсу окремо. */
export function ruleText(i18n: TranslocoService, r: RuleSense, departments: readonly AdminDepartment[]): string {
  const t = (key: string, p?: Record<string, unknown>) => i18n.translate(`devAdmin.rule.say.${key}`, p);
  const names = r.departmentIds.map((id) => departments.find((d) => d.id === id)?.name);
  const where = !r.departmentIds.length ? t('everywhere') : names.every(Boolean) ? t('in', { names: names.join(', ') }) : t('inCount', { n: names.length });
  const who = r.positionIds.length ? ` ${t('positions', { n: r.positionIds.length })}` : '';
  const title = r.targetTitle || '…';
  const only = proposesOnly(r.trigger);
  const act = r.target === 'program' ? 'program' : r.kind === 'recommended' ? 'recommend' : 'assign';
  const does = t(only ? `propose.${act}` : act, { title });
  const due = r.target === 'program' ? '' : r.dueDays ? ` ${t('due', { n: r.dueDays })}` : r.kind === 'recommended' ? '' : ` ${t('dueCourse')}`;
  return `${t(r.trigger)} ${where}${who}, ${does}${due}.${r.skipIfCompleted ? ` ${t(only ? 'propose.skip' : 'skip')}` : ''}`;
}
