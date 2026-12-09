/**
 * Коди дозволів, що їх бекенд повертає в /bff/user. Джерело правди — бекенд (IModule.Permissions);
 * тут лише зручні константи для guard і директиви.
 */
export const PERMISSIONS = {
  requisitionRead: 'recruiting.requisition.read',
  requisitionCreate: 'recruiting.requisition.create',
  requisitionSubmit: 'recruiting.requisition.submit',
  requisitionApprove: 'recruiting.requisition.approve',
  vacancyRead: 'recruiting.vacancy.read',
  candidateRead: 'recruiting.candidate.read',
  candidateWrite: 'recruiting.candidate.write',
  candidateMerge: 'recruiting.candidate.merge',
  applicationMove: 'recruiting.application.move',
  scorecardWrite: 'recruiting.scorecard.write',
  decisionWrite: 'recruiting.decision.write',
  publicationWrite: 'recruiting.publication.write',
  questionnaireSend: 'portal.questionnaire.send',
  questionnaireStatus: 'portal.questionnaire.status',
  questionnaireRead: 'portal.questionnaire.read',
  questionnaireVerify: 'portal.questionnaire.verify',
  questionnaireExport: 'portal.questionnaire.export',
  questionnaireSecurity: 'portal.questionnaire.security',
  securityCheckWrite: 'recruiting.security-check.write',
  filesRead: 'files.read',
  orgImport: 'org.import',
  orgRead: 'org.department.read',
  togglesRead: 'settings.toggle.read',
  togglesWrite: 'settings.toggle.write',
} as const;
