import { Component, OnDestroy, OnInit } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { Router } from '@angular/router';
import { AwfaceService } from '../awface/awface.service';
import { AwfaceDocumentType, AwfaceJourneySession } from '../awface/models';

type DocumentSide = 'front' | 'back';
type DocumentStep = 'capture' | 'confirmDecline' | 'sending' | 'closed';

/** Maior lado da foto enviada; reduz fotos de celular (4000px+) para poucas centenas de KB. */
const MAX_IMAGE_SIDE = 1600;
const JPEG_QUALITY = 0.85;

/**
 * Etapa de documento (1.2.0): após a prova de vida aprovada na jornada LIVENESS_FACE_BUREAU_DOCUMENT,
 * o usuário fotografa frente e verso do RG ou da CNH dentro do prazo do Tenant ou informa que não está com ele.
 */
@Component({
  selector: 'app-journey-document',
  templateUrl: './journey-document.component.html',
  styleUrls: ['./journey-document.component.scss'],
})
export class JourneyDocumentComponent implements OnInit, OnDestroy {
  readonly sides: DocumentSide[] = ['front', 'back'];
  session: AwfaceJourneySession | null = null;
  step: DocumentStep = 'capture';
  documentType: AwfaceDocumentType | null = null;
  images: Record<DocumentSide, string | null> = { front: null, back: null };
  processing: Record<DocumentSide, boolean> = { front: false, back: false };
  errorMessage = '';
  closedTitle = '';
  closedMessage = '';
  remainingSeconds: number | null = null;

  private journeyId: string | null = null;
  private deadline: number | null = null;
  private countdown?: ReturnType<typeof setInterval>;
  private redirectTimer?: ReturnType<typeof setTimeout>;

  constructor(public awfaceService: AwfaceService, private router: Router) {}

  ngOnInit(): void {
    this.session = this.awfaceService.getActiveSession();
    this.journeyId = this.session?.id || this.awfaceService.getActiveJourneyId();
    if (!this.journeyId) {
      this.close('Jornada não encontrada', 'Abra novamente o link recebido para continuar.', false);
      return;
    }

    const deadline = this.awfaceService.getDocumentDeadline() || this.session?.documentDeadlineAt;
    this.startCountdown(deadline);

    // Confirma no servidor se a etapa continua aberta e atualiza o prazo (ex.: retomada pelo link).
    this.awfaceService.getCompletionStatus(this.journeyId).subscribe({
      next: result => {
        if (result.status === 'AWAITING_DOCUMENT') {
          this.startCountdown(result.documentDeadlineAt);
          return;
        }

        this.goToCompletion();
      },
      error: () => undefined,
    });
  }

  ngOnDestroy(): void {
    this.stopCountdown();
    if (this.redirectTimer) {
      clearTimeout(this.redirectTimer);
    }
  }

  get canSend(): boolean {
    return this.step === 'capture'
      && Boolean(this.documentType && this.images.front && this.images.back)
      && !this.processing.front
      && !this.processing.back;
  }

  get remainingLabel(): string {
    if (this.remainingSeconds === null) {
      return '';
    }

    const minutes = Math.floor(this.remainingSeconds / 60);
    const seconds = this.remainingSeconds % 60;
    return `${minutes}:${seconds.toString().padStart(2, '0')}`;
  }

  get lowTime(): boolean {
    return this.remainingSeconds !== null && this.remainingSeconds <= 120;
  }

  sideLabel(side: DocumentSide): string {
    if (side === 'front') {
      return this.documentType === 'CNH' ? 'Frente da CNH (lado da foto)' : 'Frente do RG (lado da foto)';
    }

    return this.documentType === 'CNH' ? 'Verso da CNH' : 'Verso do RG (lado dos dados)';
  }

  selectType(type: AwfaceDocumentType): void {
    this.documentType = type;
    this.errorMessage = '';
  }

  async onFileSelected(side: DocumentSide, event: Event): Promise<void> {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    input.value = '';
    if (!file) {
      return;
    }

    if (!/^image\/(jpeg|png)$/i.test(file.type) && !/\.(jpe?g|png)$/i.test(file.name)) {
      this.errorMessage = 'Use uma foto em JPEG ou PNG.';
      return;
    }

    this.errorMessage = '';
    this.processing[side] = true;
    try {
      this.images[side] = await this.resizeToJpeg(file);
    } catch {
      this.errorMessage = 'Não foi possível ler a foto. Tente fotografar novamente.';
    } finally {
      this.processing[side] = false;
    }
  }

  removeImage(side: DocumentSide): void {
    this.images[side] = null;
  }

  send(): void {
    if (!this.canSend || !this.journeyId || !this.documentType) {
      this.errorMessage = 'Escolha o tipo de documento e fotografe a frente e o verso.';
      return;
    }

    this.step = 'sending';
    this.errorMessage = '';
    this.awfaceService.uploadDocument(this.journeyId, {
      documentType: this.documentType,
      front: this.images.front!,
      back: this.images.back!,
    }).subscribe({
      next: () => {
        this.stopCountdown();
        this.awfaceService.saveCompletionResult({
          status: 'PENDING',
          message: 'Documento recebido. Estamos concluindo a validação.',
        });
        this.goToCompletion();
      },
      error: (error: HttpErrorResponse) => this.handleError(error),
    });
  }

  askDecline(): void {
    this.step = 'confirmDecline';
    this.errorMessage = '';
  }

  cancelDecline(): void {
    this.step = 'capture';
  }

  confirmDecline(): void {
    if (!this.journeyId) {
      return;
    }

    this.step = 'sending';
    this.awfaceService.declineDocument(this.journeyId).subscribe({
      next: () => {
        this.stopCountdown();
        this.awfaceService.saveCompletionResult({
          status: 'PENDING',
          message: 'Registramos que você está sem o documento. O processo seguirá para análise.',
        });
        this.goToCompletion();
      },
      error: (error: HttpErrorResponse) => this.handleError(error),
    });
  }

  getTenantLogo(): string {
    return this.awfaceService.getJourneyLogoSource(this.session);
  }

  private handleError(error: HttpErrorResponse): void {
    const code = error?.error?.code;
    if (error.status === 410 || code === 'DOCUMENT_TIMEOUT') {
      this.close('O prazo para enviar o documento terminou', 'O processo seguirá para análise.', true);
      return;
    }

    if (error.status === 409) {
      this.goToCompletion();
      return;
    }

    this.step = 'capture';
    if (error.status === 400 && Array.isArray(error.error)) {
      this.errorMessage = error.error.map((item: { message: string }) => item.message).join(' ');
      return;
    }

    if (error.status === 413) {
      this.errorMessage = 'As fotos ficaram grandes demais. Fotografe novamente.';
      return;
    }

    this.errorMessage = 'Não foi possível enviar agora. Verifique sua conexão e tente novamente.';
  }

  private startCountdown(deadlineIso?: string | null): void {
    const deadline = deadlineIso ? Date.parse(deadlineIso) : NaN;
    if (Number.isNaN(deadline)) {
      return;
    }

    this.deadline = deadline;
    this.awfaceService.saveDocumentDeadline(deadlineIso!);
    this.stopCountdown();
    this.tick();
    this.countdown = setInterval(() => this.tick(), 1000);
  }

  private tick(): void {
    if (this.deadline === null) {
      return;
    }

    this.remainingSeconds = Math.max(0, Math.ceil((this.deadline - Date.now()) / 1000));
    if (this.remainingSeconds === 0 && this.step !== 'closed') {
      this.close('O prazo para enviar o documento terminou', 'O processo seguirá para análise.', true);
    }
  }

  private stopCountdown(): void {
    if (this.countdown) {
      clearInterval(this.countdown);
      this.countdown = undefined;
    }
  }

  private close(title: string, message: string, redirect: boolean): void {
    this.stopCountdown();
    this.step = 'closed';
    this.closedTitle = title;
    this.closedMessage = message;
    if (redirect) {
      this.awfaceService.saveCompletionResult({ status: 'PENDING', message });
      this.redirectTimer = setTimeout(() => this.goToCompletion(), 4000);
    }
  }

  private goToCompletion(): void {
    this.router.navigateByUrl('/journey-completion');
  }

  /** Reduz a foto e converte para JPEG no navegador, preservando a leitura do documento. */
  private resizeToJpeg(file: File): Promise<string> {
    return new Promise((resolve, reject) => {
      const url = URL.createObjectURL(file);
      const image = new Image();
      image.onload = () => {
        try {
          const scale = Math.min(1, MAX_IMAGE_SIDE / Math.max(image.naturalWidth, image.naturalHeight));
          const canvas = document.createElement('canvas');
          canvas.width = Math.round(image.naturalWidth * scale);
          canvas.height = Math.round(image.naturalHeight * scale);
          const context = canvas.getContext('2d');
          if (!context) {
            reject(new Error('Canvas indisponível'));
            return;
          }

          context.drawImage(image, 0, 0, canvas.width, canvas.height);
          resolve(canvas.toDataURL('image/jpeg', JPEG_QUALITY));
        } catch (error) {
          reject(error);
        } finally {
          URL.revokeObjectURL(url);
        }
      };
      image.onerror = () => {
        URL.revokeObjectURL(url);
        reject(new Error('Imagem inválida'));
      };
      image.src = url;
    });
  }
}
