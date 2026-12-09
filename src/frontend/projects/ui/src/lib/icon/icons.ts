import {
  Bell, BriefcaseBusiness, CalendarDays, ChartColumn, Check, ChevronDown, CircleCheck, CircleX,
  FilePlus, FileText, FileUp, GraduationCap, Heart, House, Info, LogIn, LogOut, Medal, Network,
  Plus, Search, Settings, Shield, ToggleRight, TriangleAlert, Upload, UserCog, Users, X,
  type IconNode,
} from 'lucide';

/** Реєстр іконок Lucide (ISC). Додаючи іконку — додайте її тут, щоб вона потрапила в збірку. */
export const UI_ICONS = {
  bell: Bell,
  briefcase: BriefcaseBusiness,
  calendar: CalendarDays,
  chart: ChartColumn,
  check: Check,
  'chevron-down': ChevronDown,
  'circle-check': CircleCheck,
  'circle-x': CircleX,
  'file-plus': FilePlus,
  'file-text': FileText,
  'file-up': FileUp,
  graduation: GraduationCap,
  heart: Heart,
  home: House,
  info: Info,
  'log-in': LogIn,
  'log-out': LogOut,
  medal: Medal,
  network: Network,
  plus: Plus,
  search: Search,
  settings: Settings,
  shield: Shield,
  toggle: ToggleRight,
  alert: TriangleAlert,
  upload: Upload,
  'user-cog': UserCog,
  users: Users,
  x: X,
} satisfies Record<string, IconNode>;

export type UiIconName = keyof typeof UI_ICONS;
