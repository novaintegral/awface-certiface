import { Component, OnDestroy, OnInit } from '@angular/core';
import { Router } from '@angular/router';
import { AwfaceService } from '../awface/awface.service';
import {
  AwfaceAdminRole,
  AwfaceReviewAction,
  AwfaceDocumentQuality,
  AwfaceReviewDetail,
  AwfaceReviewImage,
  AwfaceReviewIndicators,
  AwfaceReviewQueueItem,
  AwfaceReviewVerdict,
} from '../awface/models';
import { AWFACE_VERSION } from '../core/release-version';

/**
 * 1.3.0 - Mesa de Verificação: fila das jornadas de risco médio em revisão, evidências (face e documento) e veredito.
 * O AWFace decide sobre a identidade; o sistema de origem aplica a consequência (liberar, assinar ou bloquear).
 */
@Component({
  selector: 'app-admin-review',
  templateUrl: './admin-review.component.html',
  styleUrls: ['./admin.component.scss'],
})
export class AdminReviewComponent implements OnInit, OnDestroy {
  private static readonly RefreshMs = 60_000;

  readonly awfaceVersion = AWFACE_VERSION;
  role: AwfaceAdminRole | null = null;

  items: AwfaceReviewQueueItem[] = [];
  tenantFilter = '';
  cpfSearch = '';
  cpfApplied = '';
  detail: AwfaceReviewDetail | null = null;
  indicators: AwfaceReviewIndicators | null = null;

  verdict: AwfaceReviewVerdict | '' = '';
  action: AwfaceReviewAction | '' = '';
  justification = '';

  message = '';
  error = '';
  loadingDetail = false;
  saving = false;

  private refreshTimer: ReturnType<typeof setInterval> | null = null;

  constructor(private awfaceService: AwfaceService, private router: Router) {}

  ngOnInit(): void {
    this.role = this.awfaceService.getAdminRole();
    this.refresh();
    this.refreshTimer = setInterval(() => this.loadQueue(), AdminReviewComponent.RefreshMs);
  }

  ngOnDestroy(): void {
    if (this.refreshTimer) {
      clearInterval(this.refreshTimer);
    }
  }

  get tenants(): { id: string; name: string }[] {
    const unique = new Map<string, string>();
    this.items.forEach(item => unique.set(item.tenantId, item.tenantName));
    return Array.from(unique.entries()).map(([id, name]) => ({ id, name }));
  }

  get filteredItems(): AwfaceReviewQueueItem[] {
    return this.tenantFilter ? this.items.filter(item => item.tenantId === this.tenantFilter) : this.items;
  }

  get canDecide(): boolean {
    return this.detail?.reviewStatus === 'PENDING' && !this.saving;
  }

  refresh(): void {
    this.loadQueue();
    this.loadIndicators();
  }

  get cpfComplete(): boolean {
    return this.cpfSearch.replace(/\D/g, '').length === 11;
  }

  onCpfInput(value: string): void {
    const digits = (value || '').replace(/\D/g, '').slice(0, 11);
    let masked = digits;
    if (digits.length > 9) {
      masked = `${digits.slice(0, 3)}.${digits.slice(3, 6)}.${digits.slice(6, 9)}-${digits.slice(9)}`;
    } else if (digits.length > 6) {
      masked = `${digits.slice(0, 3)}.${digits.slice(3, 6)}.${digits.slice(6)}`;
    } else if (digits.length > 3) {
      masked = `${digits.slice(0, 3)}.${digits.slice(3)}`;
    }
    setTimeout(() => this.cpfSearch = masked);
  }

  searchByCpf(): void {
    const digits = this.cpfSearch.replace(/\D/g, '');
    if (digits.length !== 11) {
      this.error = 'Informe o CPF completo (11 dígitos).';
      return;
    }
    this.error = '';
    this.cpfApplied = digits;
    this.loadQueue();
  }

  clearCpf(): void {
    this.cpfSearch = '';
    this.cpfApplied = '';
    this.error = '';
    this.loadQueue();
  }

  loadQueue(): void {
    this.awfaceService.listPendingReviews(undefined, this.cpfApplied || undefined).subscribe({
      next: items => this.items = items,
      error: error => this.error = this.describeError(error, 'Não foi possível carregar a fila da Mesa.'),
    });
  }

  loadIndicators(): void {
    this.awfaceService.getReviewIndicators().subscribe({
      next: indicators => this.indicators = indicators,
      error: () => this.indicators = null,
    });
  }

  open(item: AwfaceReviewQueueItem): void {
    this.message = '';
    this.error = '';
    this.loadingDetail = true;
    this.resetForm();
    this.awfaceService.getReview(item.journeyId).subscribe({
      next: detail => {
        this.detail = detail;
        this.loadingDetail = false;
      },
      error: error => {
        this.loadingDetail = false;
        this.detail = null;
        this.error = this.describeError(error, 'Não foi possível abrir a jornada.');
      },
    });
  }

  decide(): void {
    if (!this.detail) {
      return;
    }

    this.message = '';
    this.error = '';
    if (!this.verdict) {
      this.error = 'Escolha aprovar ou reprovar.';
      return;
    }

    if (this.verdict === 'REJECTED' && !this.justification.trim()) {
      this.error = 'Informe a justificativa da reprovação.';
      return;
    }

    if (this.verdict === 'APPROVED' && this.detail.actionRequired && !this.highRisk && !this.action) {
      this.error = 'Esta jornada pede a escolha da Mesa: liberar a assinatura ou assinar pelo signatário.';
      return;
    }

    this.saving = true;
    const journeyId = this.detail.journeyId;
    this.awfaceService.decideReview(journeyId, {
      verdict: this.verdict,
      action: this.verdict === 'APPROVED' && this.detail.actionRequired && !this.highRisk ? this.action || undefined : undefined,
      justification: this.justification.trim() || undefined,
    }).subscribe({
      next: () => {
        this.saving = false;
        this.message = this.highRisk
          ? this.verdict === 'APPROVED'
            ? 'Desbloqueio registrado: o sistema de origem libera uma nova tentativa ao signatário.'
            : 'Bloqueio mantido e informado ao sistema de origem.'
          : this.verdict === 'APPROVED' ? 'Aprovação registrada e enviada ao sistema de origem.' : 'Reprovação registrada e enviada ao sistema de origem.';
        this.items = this.items.filter(item => item.journeyId !== journeyId);
        this.detail = null;
        this.resetForm();
        this.loadIndicators();
      },
      error: error => {
        this.saving = false;
        this.error = this.describeError(error, 'Não foi possível registrar o veredito.');
      },
    });
  }

  close(): void {
    this.detail = null;
    this.resetForm();
  }

  imageSource(image?: AwfaceReviewImage): string | null {
    return image ? `data:${image.contentType};base64,${image.imageBase64}` : null;
  }

  formatCpf(cpf: string): string {
    const digits = (cpf || '').replace(/\D/g, '');
    return digits.length === 11 ? `${digits.slice(0, 3)}.${digits.slice(3, 6)}.${digits.slice(6, 9)}-${digits.slice(9)}` : cpf;
  }

  riskLabel(level?: string): string {
    return level === 'LOW' ? 'Baixo' : level === 'MEDIUM' ? 'Médio' : level === 'HIGH' ? 'Alto' : '-';
  }

  /** 1.4.0: resumo das medidas da foto conferidas no envio (resolução, nitidez, luz e reflexo). */
  qualityLabel(quality: AwfaceDocumentQuality): string {
    const glare = quality.glare > 0 ? ` · reflexo ${(quality.glare * 100).toFixed(1)}%` : ' · sem reflexo';
    return `${quality.width}×${quality.height} px · nitidez ${Math.round(quality.sharpness)} · luz ${Math.round(quality.brightness)}${glare}`;
  }

  documentLabel(outcome?: string, type?: string): string {
    if (outcome === 'CAPTURED') {
      return `Enviado${type ? ` (${type})` : ''}`;
    }

    return outcome === 'DECLINED' ? 'Recusado pelo titular' : outcome === 'TIMEOUT' ? 'Prazo vencido' : 'Não pedido';
  }

  /** 1.5.0: jornada de risco alto (a Mesa decide se libera nova tentativa). */
  get highRisk(): boolean {
    return this.detail?.riskLevel === 'HIGH';
  }

  verdictLabel(verdict?: string): string {
    return verdict === 'APPROVED' ? 'Aprovada' : verdict === 'REJECTED' ? 'Reprovada' : 'Em análise';
  }

  actionLabel(action?: string): string {
    return action === 'RELEASE' ? 'liberar a assinatura'
      : action === 'AUTO_SIGN' ? 'assinar pelo signatário'
        : action === 'UNBLOCK' ? 'nova tentativa liberada' : '';
  }

  logout(): void {
    this.awfaceService.logoutAdmin();
    this.router.navigateByUrl('/admin');
  }

  private resetForm(): void {
    this.verdict = '';
    this.action = '';
    this.justification = '';
  }

  private describeError(error: any, fallback: string): string {
    const body = error?.error;
    if (Array.isArray(body) && body.length) {
      return body.map((item: { message?: string }) => item.message).filter(Boolean).join(' ');
    }

    return body?.detail || body?.message || fallback;
  }
}
