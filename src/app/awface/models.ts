export type AwfaceJourneyType = 'LIVENESS' | 'LIVENESS_FACE_BUREAU' | 'LIVENESS_FACE_BUREAU_DOCUMENT';

export type AwfaceLivenessEngine = 'V9' | 'V10';

export type AwfaceTenantStatus = 'ACTIVE' | 'BLOCKED' | 'CANCELLED';

export type AwfaceTenantTheme = 'LIGHT' | 'DARK';

export type AwfaceConsentDecision = 'ACCEPTED' | 'REFUSED';

export interface AwfaceLivenessCredential {
  journeyType: AwfaceJourneyType;
  providerUser: string;
  /** Enviada somente ao alterar. A API nunca devolve a senha; vazio mantém a atual. */
  providerPass?: string;
  hasProviderPass?: boolean;
}

export interface AwfaceTenant {
  id: string;
  name: string;
  integrationToken: string;
  status: AwfaceTenantStatus;
  termsUrl: string;
  privacyUrl: string;
  logoBase64?: string;
  theme: AwfaceTenantTheme;
  primaryColor: string;
  secondaryColor: string;
  callbackUrl: string;
  secureCallbackToken: string;
  callbackOAuthEnabled: boolean;
  callbackOAuthTokenUrl?: string;
  callbackOAuthClientId?: string;
  /** Enviado somente ao alterar. A API nunca devolve o segredo; vazio mantém o atual. */
  callbackOAuthClientSecret?: string;
  hasCallbackOAuthClientSecret?: boolean;
  credentials: AwfaceLivenessCredential[];
  /** 1.2.0: prazo (min) para enviar o documento na jornada com documento. 5 a 60, padrão 15. */
  documentCaptureMinutes?: number;
  /** 1.3.0: Mesa de Verificação habilitada (o risco médio entra em revisão). */
  reviewEnabled?: boolean;
  /** 1.4.0: como o titular envia o documento (foto pela câmera, PDF ou os dois). Padrão CAMERA. */
  documentCaptureMode?: AwfaceDocumentCaptureMode;
  createdAt: string;
  updatedAt: string;
}

/** 1.2.0: variantes de risco por Tenant e provedor. */
export type AwfaceBiometricProvider = 'CERTIFACE';
export type AwfaceRiskLevel = 'LOW' | 'MEDIUM' | 'HIGH';

export interface AwfaceRiskBand {
  score: number;
  riskLevel: AwfaceRiskLevel;
}

export interface AwfaceRiskVariant {
  provider: AwfaceBiometricProvider;
  name: string;
  bands: AwfaceRiskBand[];
  complete: boolean;
  problems: string[];
  updatedAt?: string;
}

export interface AwfaceProviderCatalog {
  provider: AwfaceBiometricProvider;
  scores: number[];
}

export interface AwfaceJourneySubject {
  cpf: string;
  fullName: string;
  birthDate: string;
  externalClientId: string;
}

export interface AwfaceJourneyStartRequest extends AwfaceJourneySubject {
  integrationToken: string;
  journeyType: AwfaceJourneyType;
}

export interface AwfaceJourneyLaunchRequest extends AwfaceJourneyStartRequest {
  hostReference?: string;
  metadata?: Record<string, unknown>;
}

export interface AwfaceJourneyLaunchResponse {
  journeyId: string;
  launchToken: string;
  launchUrl: string;
  expiresAt: string;
}

export interface AwfaceJourneyLaunchResolveResponse {
  session: AwfaceJourneySession;
}

/** Dados públicos do Tenant expostos ao usuário final (sem tokens nem credenciais). */
export interface AwfaceJourneyTenant {
  id: string;
  name: string;
  termsUrl: string;
  privacyUrl: string;
  theme: AwfaceTenantTheme;
  primaryColor: string;
  secondaryColor: string;
  logoBase64?: string;
}

export interface AwfaceJourneySession {
  id: string;
  tenant: AwfaceJourneyTenant;
  journeyType: AwfaceJourneyType;
  livenessEngine: AwfaceLivenessEngine;
  subject: Pick<AwfaceJourneySubject, 'fullName'>;
  /** Token da sessão da jornada, enviado no header X-AWFace-Journey-Token. */
  sessionToken?: string;
  sessionTokenExpiresAt?: string;
  status: 'CREATED' | 'CONSENT_ACCEPTED' | 'CONSENT_REFUSED' | 'APPKEY_CREATED' | 'LIVENESS_STARTED' | 'COMPLETED' | 'FAILED' | 'AWAITING_DOCUMENT';
  /** 1.2.0: prazo para enviar o documento, quando a jornada está em AWAITING_DOCUMENT. */
  documentDeadlineAt?: string | null;
  appkey?: string;
  consentAt?: string;
  refusalAt?: string;
  createdAt: string;
  updatedAt: string;
}

export interface AwfaceValidationError {
  field: string;
  message: string;
}

export interface AwfaceAdminCredentials {
  email: string;
  password: string;
}

export interface AwfaceAdminLoginResponse {
  authenticated: boolean;
  accessToken: string;
  expiresAt: string;
  email: string;
  role?: AwfaceAdminRole;
  displayName?: string;
}

/** 1.3.0: papéis. ADMIN cadastra e vê todos os Tenants; SUPERVISOR e ANALYST usam a Mesa nos Tenants atribuídos. */
export type AwfaceAdminRole = 'ADMIN' | 'SUPERVISOR' | 'ANALYST';

export interface AwfaceAdminUser {
  id?: string;
  email: string;
  displayName?: string;
  role: AwfaceAdminRole;
  active: boolean;
  /** Enviada só ao criar ou alterar a senha. */
  password?: string;
  tenantIds: string[];
}

/** 1.3.0: Mesa de Verificação. */
export type AwfaceReviewStatus = 'PENDING' | 'APPROVED' | 'REJECTED';
export type AwfaceReviewVerdict = 'APPROVED' | 'REJECTED';
/** UNBLOCK (1.5.0): alto risco, nova tentativa liberada pela Mesa. */
export type AwfaceReviewAction = 'RELEASE' | 'AUTO_SIGN' | 'UNBLOCK';

export interface AwfaceReviewQueueItem {
  journeyId: string;
  tenantId: string;
  tenantName: string;
  externalClientId: string;
  round: number;
  startedAt: string;
  riskLevel?: AwfaceRiskLevel;
  riskScore?: number;
  documentCaptured: boolean;
  actionRequired: boolean;
  /** Nome do titular, para leitura do analista. */
  fullName?: string;
  /** CPF do titular, formatado (123.456.789-01). */
  cpf?: string;
}

export interface AwfaceReviewImage {
  contentType: string;
  imageBase64: string;
}

export interface AwfaceReviewRound {
  round: number;
  startedAt: string;
  reopenReason?: string;
  verdict?: AwfaceReviewVerdict;
  action?: AwfaceReviewAction;
  analystName?: string;
  analystOrigin?: 'ADMIN' | 'INTEGRATION';
  justification?: string;
  decidedAt?: string;
}

export interface AwfaceReviewDetail {
  journeyId: string;
  tenantId: string;
  tenantName: string;
  externalClientId: string;
  fullName: string;
  cpf: string;
  birthDate: string;
  provider: string;
  riskVariant?: string;
  livenessResult?: string;
  riskLevel?: AwfaceRiskLevel;
  riskScore?: number;
  documentOutcome?: string;
  documentType?: string;
  reviewStatus?: AwfaceReviewStatus;
  reviewRound: number;
  actionRequired: boolean;
  createdAt: string;
  face?: AwfaceReviewImage;
  documentFront?: AwfaceReviewImage;
  documentBack?: AwfaceReviewImage;
  rounds: AwfaceReviewRound[];
  /** 1.4.0: CAMERA ou PDF. */
  documentSource?: AwfaceDocumentSource;
  /** 1.4.0: SINGLE_PAGE quando frente e verso vieram na mesma página do PDF. */
  documentLayout?: AwfaceDocumentLayout;
  /** 1.4.0: medidas da foto (câmera) conferidas no envio. */
  documentQuality?: { front?: AwfaceDocumentQuality; back?: AwfaceDocumentQuality };
}

export interface AwfaceDocumentQuality {
  width: number;
  height: number;
  brightness: number;
  contrast: number;
  glare: number;
  sharpness: number;
}

export interface AwfaceReviewVerdictRequest {
  verdict: AwfaceReviewVerdict;
  action?: AwfaceReviewAction;
  justification?: string;
}

export interface AwfaceReviewIndicators {
  from: string;
  to: string;
  tenants: { tenantId: string; tenantName: string; pending: number; approved: number; rejected: number; averageDecisionMinutes?: number }[];
  analysts: { analystName: string; approved: number; rejected: number; averageDecisionMinutes?: number }[];
}

/** DEFERRED: prova de vida concluída; a entrega ao sistema de origem segue em retentativa automática. */
export type AwfaceCompletionStatus = 'PENDING' | 'SUCCESS' | 'DEFERRED' | 'FAILED' | 'AWAITING_DOCUMENT';

/** 1.2.0: documentos aceitos na etapa de documento. */
export type AwfaceDocumentType = 'RG' | 'CNH';

export interface AwfaceDocumentUploadRequest {
  documentType: AwfaceDocumentType;
  /** Foto em base64 (data URL JPEG/PNG). */
  front: string;
  back: string;
}

/** 1.4.0: modo de envio do documento por Tenant. */
export type AwfaceDocumentCaptureMode = 'CAMERA' | 'PDF' | 'CAMERA_OR_PDF';
export type AwfaceDocumentSource = 'CAMERA' | 'PDF';
export type AwfaceDocumentLayout = 'FRONT_BACK' | 'SINGLE_PAGE';

export const AWFACE_DOCUMENT_CAPTURE_MODE_LABELS: Record<AwfaceDocumentCaptureMode, string> = {
  CAMERA: 'Somente foto pela câmera',
  PDF: 'Somente arquivo PDF',
  CAMERA_OR_PDF: 'Foto ou PDF (o titular escolhe)',
};

/**
 * 1.4.0: documento em PDF — 1 arquivo de 1 página (frente e verso juntos), 1 arquivo de 2 páginas
 * ou 2 arquivos de 1 página (frente e verso). Arquivos em base64 (data URL).
 */
export interface AwfaceDocumentPdfUploadRequest {
  documentType: AwfaceDocumentType;
  files: string[];
}

export interface AwfaceCompletionResult {
  status: AwfaceCompletionStatus;
  message: string;
  callbackStatus?: number;
  deliveredAt?: string;
  /** 1.2.0: presente quando status = AWAITING_DOCUMENT. */
  documentDeadlineAt?: string | null;
  /** 1.4.0: presente quando status = AWAITING_DOCUMENT. */
  documentCaptureMode?: AwfaceDocumentCaptureMode;
}

export const AWFACE_JOURNEY_LABELS: Record<AwfaceJourneyType, string> = {
  LIVENESS: 'Liveness',
  LIVENESS_FACE_BUREAU: 'Liveness + Bureau de faces',
  LIVENESS_FACE_BUREAU_DOCUMENT: 'Liveness + Bureau de faces + Documentoscopia',
};
