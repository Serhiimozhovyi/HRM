import { TranslocoService } from '@jsverse/transloco';
import { AdminDepartment } from '../admin/admin-common';

export const TRIGGERS = ['hire', 'transfer', 'manager'] as const;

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
  const does = r.target === 'program' ? t('program', { title }) : t(r.kind === 'recommended' ? 'recommend' : 'assign', { title });
  const due = r.target === 'program' ? '' : r.dueDays ? ` ${t('due', { n: r.dueDays })}` : r.kind === 'recommended' ? '' : ` ${t('dueCourse')}`;
  return `${t(r.trigger)} ${where}${who}, ${does}${due}.${r.skipIfCompleted ? ` ${t('skip')}` : ''}`;
}
