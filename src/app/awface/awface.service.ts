import { Injectable } from '@angular/core';
import { HttpClient } from '@angular/common/http';
import { Observable, catchError, map, of, tap, throwError } from 'rxjs';
import { environment } from 'src/environments/environment';
import {
  AWFACE_JOURNEY_LABELS,
  AwfaceAdminCredentials,
  AwfaceAdminLoginResponse,
  AwfaceAdminRole,
  AwfaceAdminUser,
  AwfaceReviewDetail,
  AwfaceReviewIndicators,
  AwfaceReviewQueueItem,
  AwfaceReviewVerdictRequest,
  AwfaceConsentDecision,
  AwfaceCompletionResult,
  AwfaceDocumentPdfUploadRequest,
  AwfaceDocumentUploadRequest,
  AwfaceJourneyLaunchResolveResponse,
  AwfaceLivenessEngine,
  AwfaceJourneySession,
  AwfaceJourneyStartRequest,
  AwfaceJourneyType,
  AwfaceProviderCatalog,
  AwfaceRiskBand,
  AwfaceRiskVariant,
  AwfaceTenant,
} from './models';
import { onlyDigits, validateJourneyStart } from './awface-validators';

const ADMIN_SESSION_KEY = 'awface.admin.session';
const ACTIVE_SESSION_KEY = 'awface.activeJourneySessionId';
const ACTIVE_SESSION_SOURCE_KEY = 'awface.activeJourneySource';
const COMPLETION_KEY = 'awface.completion';
const DOCUMENT_DEADLINE_KEY = 'awface.documentDeadline';
const APPKEY_KEY = 'appkey';
const TENANT_LOGO_URL_KEY = 'awface.tenantLogoUrl';
const JOURNEY_SUBJECT_NAME_KEY = 'awface.journeySubjectName';
const JOURNEY_TYPE_KEY = 'awface.journeyType';
const LIVENESS_ENGINE_KEY = 'awface.livenessEngine';
const JOURNEY_TOKEN_KEY = 'awface.journeyToken';
const LEGACY_LOCAL_STORAGE_KEYS = [
  'awface.sessions',
  'awface.tenants',
  'awface.deviceLocation',
  'awface.completion',
  'awface.activeJourneySessionId',
  'awface.activeJourneySource',
  'awface.admin.session',
  'hasLiveness',
];

interface AwfaceRuntimeState {
  appkey?: string;
  deviceLocation?: unknown;
  journeyToken?: string;
}

interface AwfaceAdminSession {
  token: string;
  expiresAt: string;
  email: string;
  role?: AwfaceAdminRole;
  displayName?: string;
}

@Injectable({ providedIn: 'root' })
export class AwfaceService {
  private readonly apiBaseUrl = environment.awfaceApiUrl || '';
  private activeSession: AwfaceJourneySession | null = null;
  private runtimeState: AwfaceRuntimeState = {};

  constructor(private http: HttpClient) {
    this.clearLegacySensitiveLocalStorage();
    this.runtimeState.journeyToken = sessionStorage.getItem(JOURNEY_TOKEN_KEY) || undefined;
    (window as any).__awfaceRuntime = this.runtimeState;
  }

  /** Autenticação exclusivamente no servidor; não há mais validação local de senha. */
  loginAdminRemote(credentials: AwfaceAdminCredentials): Observable<boolean> {
    return this.http.post<AwfaceAdminLoginResponse>(`${this.apiBaseUrl}/api/awface/admin/login`, credentials).pipe(
      map(response => {
        if (!response?.authenticated || !response.accessToken) {
          return false;
        }

        const session: AwfaceAdminSession = {
          token: response.accessToken,
          expiresAt: response.expiresAt,
          email: response.email,
          role: response.role || 'ADMIN',
          displayName: response.displayName,
        };
        sessionStorage.setItem(ADMIN_SESSION_KEY, JSON.stringify(session));
        return true;
      }),
      catchError(() => of(false))
    );
  }

  logoutAdmin(): void {
    localStorage.removeItem(ADMIN_SESSION_KEY);
    sessionStorage.removeItem(ADMIN_SESSION_KEY);
  }

  isAdminAuthenticated(): boolean {
    return Boolean(this.getAdminToken());
  }

  getAdminToken(): string | null {
    const raw = sessionStorage.getItem(ADMIN_SESSION_KEY);
    if (!raw) {
      return null;
    }

    try {
      const session = JSON.parse(raw) as AwfaceAdminSession;
      if (!session.token || !session.expiresAt || new Date(session.expiresAt).getTime() <= Date.now()) {
        this.logoutAdmin();
        return null;
      }

      return session.token;
    } catch {
      this.logoutAdmin();
      return null;
    }
  }

  /** Papel do usuário logado (sessões anteriores à 1.3.0 são ADMIN). */
  getAdminRole(): AwfaceAdminRole | null {
    if (!this.getAdminToken()) {
      return null;
    }

    try {
      const session = JSON.parse(sessionStorage.getItem(ADMIN_SESSION_KEY) || '{}') as AwfaceAdminSession;
      return session.role || 'ADMIN';
    } catch {
      return null;
    }
  }

  /** Tela inicial após o login: cadastro para ADMIN, Mesa de Verificação para os demais. */
  getAdminHomeUrl(): string {
    return this.getAdminRole() === 'ADMIN' ? '/admin/tenants' : '/admin/review';
  }

  // ---------------------------------------------------------------- 1.3.0: usuários e Mesa de Verificação

  listAdminUsers(): Observable<AwfaceAdminUser[]> {
    return this.http.get<AwfaceAdminUser[]>(`${this.apiBaseUrl}/api/awface/admin/users`);
  }

  saveAdminUser(user: AwfaceAdminUser): Observable<AwfaceAdminUser> {
    return this.http.post<AwfaceAdminUser>(`${this.apiBaseUrl}/api/awface/admin/users`, {
      ...user,
      password: user.password || null,
      tenantIds: user.role === 'ADMIN' ? [] : user.tenantIds,
    });
  }

  /** cpf: busca exata (11 dígitos); o AWFace guarda o CPF como hash. */
  listPendingReviews(tenantId?: string, cpf?: string): Observable<AwfaceReviewQueueItem[]> {
    const params = new URLSearchParams();
    if (tenantId) {
      params.set('tenantId', tenantId);
    }
    if (cpf) {
      params.set('cpf', cpf);
    }
    const query = params.toString() ? `?${params.toString()}` : '';
    return this.http.get<AwfaceReviewQueueItem[]>(`${this.apiBaseUrl}/api/awface/review/pending${query}`);
  }

  getReview(journeyId: string): Observable<AwfaceReviewDetail> {
    return this.http.get<AwfaceReviewDetail>(`${this.apiBaseUrl}/api/awface/review/${journeyId}`);
  }

  decideReview(journeyId: string, request: AwfaceReviewVerdictRequest): Observable<unknown> {
    return this.http.post(`${this.apiBaseUrl}/api/awface/review/${journeyId}/verdict`, request);
  }

  getReviewIndicators(): Observable<AwfaceReviewIndicators> {
    return this.http.get<AwfaceReviewIndicators>(`${this.apiBaseUrl}/api/awface/review/indicators`);
  }

  getJourneyToken(): string | null {
    return this.runtimeState.journeyToken || sessionStorage.getItem(JOURNEY_TOKEN_KEY);
  }

  listTenants(): Observable<AwfaceTenant[]> {
    return this.http.get<AwfaceTenant[]>(`${this.apiBaseUrl}/api/awface/admin/tenants`).pipe(
      map(tenants => tenants.map(tenant => this.withTenantDefaults(tenant)))
    );
  }

  saveTenant(tenant: AwfaceTenant): Observable<AwfaceTenant> {
    const now = new Date().toISOString();
    const normalized: AwfaceTenant = {
      ...tenant,
      id: tenant.id || crypto.randomUUID(),
      integrationToken: tenant.integrationToken || this.createIntegrationToken(),
      theme: tenant.theme || 'LIGHT',
      primaryColor: this.normalizeColor(tenant.primaryColor, '#007060'),
      secondaryColor: this.normalizeColor(tenant.secondaryColor, '#315f88'),
      callbackOAuthEnabled: Boolean(tenant.callbackOAuthEnabled),
      createdAt: tenant.createdAt || now,
      updatedAt: now,
    };

    return this.http.post<AwfaceTenant>(`${this.apiBaseUrl}/api/awface/admin/tenants`, normalized);
  }

  updateTenantStatus(tenantId: string, status: AwfaceTenant['status']): Observable<AwfaceTenant> {
    return this.http.patch<AwfaceTenant>(`${this.apiBaseUrl}/api/awface/admin/tenants/${tenantId}/status`, { status });
  }

  listProviders(): Observable<AwfaceProviderCatalog[]> {
    return this.http.get<AwfaceProviderCatalog[]>(`${this.apiBaseUrl}/api/awface/admin/providers`);
  }

  listRiskVariants(tenantId: string): Observable<AwfaceRiskVariant[]> {
    return this.http.get<AwfaceRiskVariant[]>(`${this.apiBaseUrl}/api/awface/admin/tenants/${tenantId}/risk-variants`);
  }

  saveRiskVariant(tenantId: string, variant: Pick<AwfaceRiskVariant, 'provider' | 'name'>, bands: AwfaceRiskBand[]): Observable<AwfaceRiskVariant> {
    return this.http.put<AwfaceRiskVariant>(
      `${this.apiBaseUrl}/api/awface/admin/tenants/${tenantId}/risk-variants/${variant.provider}/${encodeURIComponent(variant.name)}`,
      { bands }
    );
  }

  deleteRiskVariant(tenantId: string, variant: Pick<AwfaceRiskVariant, 'provider' | 'name'>): Observable<unknown> {
    return this.http.delete(
      `${this.apiBaseUrl}/api/awface/admin/tenants/${tenantId}/risk-variants/${variant.provider}/${encodeURIComponent(variant.name)}`
    );
  }

  startJourney(request: AwfaceJourneyStartRequest): Observable<AwfaceJourneySession> {
    const errors = validateJourneyStart(request);
    if (errors.length) {
      return throwError(() => errors);
    }

    const sanitizedRequest = {
      ...request,
      cpf: onlyDigits(request.cpf),
      fullName: request.fullName.trim().replace(/\s+/g, ' '),
      externalClientId: request.externalClientId.trim(),
    };

    this.clearRuntimeState();
    sessionStorage.setItem(ACTIVE_SESSION_SOURCE_KEY, 'ASSISTED');

    return this.http.post<AwfaceJourneySession>(`${this.apiBaseUrl}/api/awface/journeys`, sanitizedRequest).pipe(
      tap(session => this.persistActiveSession(session))
    );
  }

  consumeJourneyLaunch(launchToken: string): Observable<AwfaceJourneySession> {
    this.clearRuntimeState();
    sessionStorage.setItem(ACTIVE_SESSION_SOURCE_KEY, 'AUTONOMOUS');

    return this.http.post<AwfaceJourneyLaunchResolveResponse>(
      `${this.apiBaseUrl}/api/awface/journey-launches/${encodeURIComponent(launchToken)}/consume`,
      {}
    ).pipe(
      map(response => response.session),
      tap(session => this.persistActiveSession(session))
    );
  }

  getActiveSession(): AwfaceJourneySession | null {
    return this.activeSession;
  }

  getActiveJourneySource(): 'ASSISTED' | 'AUTONOMOUS' {
    return sessionStorage.getItem(ACTIVE_SESSION_SOURCE_KEY) === 'AUTONOMOUS' ? 'AUTONOMOUS' : 'ASSISTED';
  }

  getActiveJourneyId(): string | null {
    return sessionStorage.getItem(ACTIVE_SESSION_KEY);
  }

  getActiveJourneySubjectName(): string | null {
    return localStorage.getItem(JOURNEY_SUBJECT_NAME_KEY);
  }

  getActiveJourneyType(): AwfaceJourneyType | null {
    const journeyType = localStorage.getItem(JOURNEY_TYPE_KEY);
    return journeyType && journeyType in AWFACE_JOURNEY_LABELS ? journeyType as AwfaceJourneyType : null;
  }

  getActiveLivenessEngine(): AwfaceLivenessEngine {
    return localStorage.getItem(LIVENESS_ENGINE_KEY) === 'V9' ? 'V9' : 'V10';
  }

  registerConsent(sessionId: string, decision: AwfaceConsentDecision): Observable<AwfaceJourneySession> {
    const endpoint = `${this.apiBaseUrl}/api/awface/journeys/${sessionId}/consent`;

    return this.http.post<AwfaceJourneySession>(endpoint, { decision }).pipe(
      tap(session => this.persistActiveSession(session))
    );
  }

  issueAppkey(session: AwfaceJourneySession, force = false): Observable<string> {
    const endpoint = `${this.apiBaseUrl}/api/awface/journeys/${session.id}/appkey?force=${force}`;

    return this.http.post<{ appkey: string }>(endpoint, {}).pipe(
      map(response => response.appkey),
      tap(appkey => this.markSessionAppkey(session.id, appkey)),
      catchError(error => throwError(() => error))
    );
  }

  getCompletionStatus(sessionId: string): Observable<AwfaceCompletionResult> {
    return this.http.get<AwfaceCompletionResult>(`${this.apiBaseUrl}/api/awface/journeys/${sessionId}/completion`);
  }

  /** 1.2.0: envia frente e verso do documento (RG ou CNH). */
  uploadDocument(sessionId: string, request: AwfaceDocumentUploadRequest): Observable<unknown> {
    return this.http.post(`${this.apiBaseUrl}/api/awface/journeys/${sessionId}/document`, request);
  }

  /** 1.4.0: envia o documento em PDF (1 ou 2 arquivos). */
  uploadDocumentPdf(sessionId: string, request: AwfaceDocumentPdfUploadRequest): Observable<unknown> {
    return this.http.post(`${this.apiBaseUrl}/api/awface/journeys/${sessionId}/document/pdf`, request);
  }

  /** 1.2.0: o usuário informa que não está com o documento; a etapa é encerrada como DECLINED. */
  declineDocument(sessionId: string): Observable<unknown> {
    return this.http.post(`${this.apiBaseUrl}/api/awface/journeys/${sessionId}/document/decline`, {});
  }

  saveDocumentDeadline(deadline: string): void {
    sessionStorage.setItem(DOCUMENT_DEADLINE_KEY, deadline);
  }

  getDocumentDeadline(): string | null {
    return sessionStorage.getItem(DOCUMENT_DEADLINE_KEY);
  }

  saveCompletionResult(result: AwfaceCompletionResult): void {
    sessionStorage.setItem(COMPLETION_KEY, JSON.stringify(result));
  }

  getCompletionResult(): AwfaceCompletionResult | null {
    const value = sessionStorage.getItem(COMPLETION_KEY);
    return value ? JSON.parse(value) : null;
  }

  getJourneyLabel(journeyType: AwfaceJourneyType): string {
    return AWFACE_JOURNEY_LABELS[journeyType];
  }

  getLogoSource(value?: string | null, fallback = '/assets/img/logo_certiface_trans.png'): string {
    const logo = value?.trim();
    if (!logo) {
      return fallback;
    }

    if (/^(data:image\/|https?:\/\/|\/assets\/)/i.test(logo)) {
      return logo;
    }

    return `data:image/png;base64,${logo.replace(/\s/g, '')}`;
  }

  getJourneyLogoSource(session?: AwfaceJourneySession | null, fallback = '/assets/img/logo_certiface_trans.png'): string {
    if (session?.id) {
      return this.createJourneyLogoUrl(session.id);
    }

    return localStorage.getItem(TENANT_LOGO_URL_KEY) || this.getLogoSource(session?.tenant.logoBase64, fallback);
  }

  getTenantThemeStyle(tenant?: Pick<AwfaceTenant, 'theme' | 'primaryColor' | 'secondaryColor'> | null): Record<string, string> {
    const primary = this.normalizeColor(tenant?.primaryColor, '#007060');
    const secondary = this.normalizeColor(tenant?.secondaryColor, '#315f88');
    const dark = tenant?.theme === 'DARK';

    return {
      '--awface-primary': primary,
      '--awface-secondary': secondary,
      '--awface-page-bg': dark ? '#0f172a' : '#ffffff',
      '--awface-panel-bg': dark ? '#111827' : '#ffffff',
      '--awface-heading': dark ? '#f8fafc' : '#07152f',
      '--awface-text': dark ? '#dbe4ee' : '#51606f',
      '--awface-muted': dark ? '#94a3b8' : '#5b6777',
      '--awface-border': dark ? '#263449' : '#e7edf3',
      '--awface-soft-primary': this.hexToRgba(primary, dark ? 0.18 : 0.12),
    };
  }

  getRuntimeAppkey(): string | undefined {
    return this.runtimeState.appkey || localStorage.getItem(APPKEY_KEY) || undefined;
  }

  getRuntimeDeviceLocation(): unknown {
    return this.runtimeState.deviceLocation;
  }

  setRuntimeDeviceLocation(deviceLocation: unknown): void {
    this.runtimeState.deviceLocation = deviceLocation;
    (window as any).__awfaceRuntime = this.runtimeState;
  }

  clearRuntimeState(): void {
    this.runtimeState = {};
    this.activeSession = null;
    (window as any).__awfaceRuntime = this.runtimeState;
    sessionStorage.removeItem(ACTIVE_SESSION_KEY);
    sessionStorage.removeItem(COMPLETION_KEY);
    sessionStorage.removeItem(DOCUMENT_DEADLINE_KEY);
    localStorage.removeItem(APPKEY_KEY);
    localStorage.removeItem(TENANT_LOGO_URL_KEY);
    localStorage.removeItem(JOURNEY_SUBJECT_NAME_KEY);
    localStorage.removeItem(JOURNEY_TYPE_KEY);
    localStorage.removeItem(LIVENESS_ENGINE_KEY);
    localStorage.removeItem('hasLiveness');
    localStorage.removeItem('awface.deviceLocation');
    sessionStorage.removeItem(JOURNEY_TOKEN_KEY);
  }

  private markSessionAppkey(sessionId: string, appkey: string): void {
    this.runtimeState.appkey = appkey;
    localStorage.setItem(APPKEY_KEY, appkey);
    (window as any).__awfaceRuntime = this.runtimeState;

    if (this.activeSession?.id !== sessionId) {
      return;
    }

    this.activeSession = {
      ...this.activeSession,
      appkey,
      status: 'APPKEY_CREATED',
      updatedAt: new Date().toISOString(),
    };
  }

  private persistActiveSession(session: AwfaceJourneySession): void {
    if (session.sessionToken) {
      this.runtimeState.journeyToken = session.sessionToken;
      sessionStorage.setItem(JOURNEY_TOKEN_KEY, session.sessionToken);
      (window as any).__awfaceRuntime = this.runtimeState;
    }

    this.activeSession = session;
    sessionStorage.setItem(ACTIVE_SESSION_KEY, session.id);
    localStorage.setItem(TENANT_LOGO_URL_KEY, this.createJourneyLogoUrl(session.id));
    localStorage.setItem(JOURNEY_SUBJECT_NAME_KEY, session.subject.fullName);
    localStorage.setItem(JOURNEY_TYPE_KEY, session.journeyType);
    localStorage.setItem(LIVENESS_ENGINE_KEY, session.livenessEngine || 'V10');
  }

  private createIntegrationToken(): string {
    return `awf_${crypto.randomUUID().replace(/-/g, '')}`;
  }

  private clearLegacySensitiveLocalStorage(): void {
    LEGACY_LOCAL_STORAGE_KEYS.forEach(key => localStorage.removeItem(key));
  }

  private createJourneyLogoUrl(journeyId: string): string {
    return `${this.apiBaseUrl}/api/awface/journeys/${journeyId}/tenant-logo`;
  }

  private withTenantDefaults(tenant: AwfaceTenant): AwfaceTenant {
    return {
      ...tenant,
      theme: tenant.theme || 'LIGHT',
      primaryColor: this.normalizeColor(tenant.primaryColor, '#007060'),
      secondaryColor: this.normalizeColor(tenant.secondaryColor, '#315f88'),
      callbackOAuthEnabled: Boolean(tenant.callbackOAuthEnabled),
      callbackOAuthTokenUrl: tenant.callbackOAuthTokenUrl || '',
      callbackOAuthClientId: tenant.callbackOAuthClientId || '',
      callbackOAuthClientSecret: tenant.callbackOAuthClientSecret || '',
      documentCaptureMinutes: tenant.documentCaptureMinutes || 15,
      reviewEnabled: Boolean(tenant.reviewEnabled),
    };
  }

  private normalizeColor(value: string | undefined, fallback: string): string {
    return value?.trim() || fallback;
  }

  private hexToRgba(color: string, alpha: number): string {
    const match = /^#?([a-f\d]{2})([a-f\d]{2})([a-f\d]{2})$/i.exec(color.trim());
    if (!match) {
      return `rgba(0, 112, 96, ${alpha})`;
    }

    const [, r, g, b] = match;
    return `rgba(${parseInt(r, 16)}, ${parseInt(g, 16)}, ${parseInt(b, 16)}, ${alpha})`;
  }
}
