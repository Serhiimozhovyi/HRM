/**
 * Коди дозволів, що їх бекенд повертає в /bff/user. Джерело правди — бекенд (IModule.Permissions);
 * тут лише зручні константи для guard і директиви.
 */
export const PERMISSIONS = {
  requisitionRead: 'recruiting.requisition.read',
  requisitionCreate: 'recruiting.requisition.create',
  requisitionSubmit: 'recruiting.requisition.submit',
  requisitionApprove: 'recruiting.requisition.approve',
  orgImport: 'org.import',
  orgRead: 'org.department.read',
  togglesRead: 'settings.toggle.read',
  togglesWrite: 'settings.toggle.write',
} as const;
