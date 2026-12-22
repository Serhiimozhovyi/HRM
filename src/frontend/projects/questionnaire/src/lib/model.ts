/**
 * Структурні типи шаблону анкети. Згенеровані клієнти (`api` для працівників, `portal-api` для кандидата) описують
 * один і той самий шаблон окремо; ці інтерфейси їм структурно сумісні, тож бібліотека не залежить від жодного з них.
 */
export type QFieldType = 'text' | 'textArea' | 'date' | 'email' | 'phone' | 'select' | 'checkbox' | 'list';

export interface QOption { value: string; label: string; }

export interface QRequiredWhen { field: string; value: string; section?: string | null; }

export interface QField {
  key: string;
  label: string;
  type: QFieldType;
  required?: boolean;
  hint?: string | null;
  maxLength?: number | string;
  maxItems?: number | string;
  minItems?: number | string;
  protected?: boolean;
  options?: QOption[] | null;
  requiredWhen?: QRequiredWhen | null;
  items?: QField[] | null;
  /** Поле розділу загального доступу, яке бачить лише служба безпеки (відомості про судимість). */
  securityOnly?: boolean;
  /** Поле входить до «Особового листка» кадровика (проєкція; бекенд віддає лише такі поля). */
  personalSheet?: boolean;
}

export interface QDocumentKind { code: string; label: string; required?: boolean; requiredWhen?: QRequiredWhen | null; }

export interface QSection {
  id: string;
  title: string;
  description?: string | null;
  securityOnly?: boolean;
  fields: QField[];
  documents?: QDocumentKind[] | null;
}

export interface QTemplate { version: number | string; sections: QSection[]; }

/** Підписи службових елементів; за замовчуванням українські (як у `ui`), застосунок може перевизначити. */
export interface QuestionnaireLabels {
  add: string;
  remove: string;
  record: string;
  choose: string;
  yes: string;
  no: string;
  empty: string;
  corrected: string;
}

export const DEFAULT_LABELS: QuestionnaireLabels = {
  add: 'Додати запис',
  remove: 'Видалити запис',
  record: 'Запис',
  choose: '— Оберіть —',
  yes: 'Так',
  no: 'Ні',
  empty: 'не вказано',
  corrected: 'виправлено кадровиком',
};
