import { Component, OnDestroy, OnInit } from '@angular/core';
import { HttpErrorResponse } from '@angular/common/http';
import { Router } from '@angular/router';
import { AwfaceService } from '../awface/awface.service';
import { AwfaceDocumentCaptureMode, AwfaceDocumentSource, AwfaceDocumentType, AwfaceJourneySession } from '../awface/models';
import { QUALITY_MESSAGES, QualityIssue, issuesOf, measureCanvas } from './document-quality';

type DocumentSide = 'front' | 'back';
type DocumentStep = 'capture' | 'confirmDecline' | 'sending' | 'closed';

/** 1.4.0: PDF escolhido pelo titular (até 2). */
interface SelectedPdf {
  name: string;
  size: number;
  dataUrl: string;
}

const MAX_PDF_FILES = 2;
const MAX_PDF_BYTES = 5 * 1024 * 1024;

/** 1.5.0: prazo vencido interrompe a prova de vida, como a recusa da CNH. */
const PRAZO_VENCIDO_MENSAGEM = 'A prova de vida foi interrompida e não poderá ser retomada. Para assinar, inicie uma nova prova de vida quando estiver com a CNH.';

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
  /** 1.5.0: só a CNH é aceita (física pela câmera ou digital em PDF). */
  documentType: AwfaceDocumentType | null = 'CNH';
  images: Record<DocumentSide, string | null> = { front: null, back: null };
  processing: Record<DocumentSide, boolean> = { front: false, back: false };
  errorMessage = '';
  closedTitle = '';
  closedMessage = '';
  remainingSeconds: number | null = null;
  /** 1.4.0: modo do Tenant (nulo até o servidor responder) e forma escolhida pelo titular. */
  captureMode: AwfaceDocumentCaptureMode | null = null;
  method: AwfaceDocumentSource | null = null;
  pdfs: SelectedPdf[] = [];
  readingPdf = false;
  /** 1.4.0: lado sendo fotografado pela câmera guiada; sem câmera, a tela usa o seletor de foto (com a mesma verificação). */
  cameraSide: DocumentSide | null = null;
  cameraUnavailable = false;
  cameraUnavailableReason = '';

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
          this.applyCaptureMode(result.documentCaptureMode || 'CAMERA');
          return;
        }

        this.goToCompletion();
      },
      error: () => this.applyCaptureMode('CAMERA'),
    });
  }

  ngOnDestroy(): void {
    this.stopCountdown();
    if (this.redirectTimer) {
      clearTimeout(this.redirectTimer);
    }
  }

  get canSend(): boolean {
    if (this.step !== 'capture' || !this.documentType) {
      return false;
    }

    if (this.method === 'PDF') {
      return this.pdfs.length > 0 && !this.readingPdf;
    }

    return this.method === 'CAMERA'
      && Boolean(this.images.front && this.images.back)
      && !this.processing.front
      && !this.processing.back;
  }

  get canChooseMethod(): boolean {
    return this.captureMode === 'CAMERA_OR_PDF';
  }

  get canAddPdf(): boolean {
    return this.pdfs.length < MAX_PDF_FILES && !this.readingPdf && this.step === 'capture';
  }

  /** Orientação do PDF conforme o que já foi escolhido. */
  get pdfHint(): string {
    if (this.pdfs.length === 0) {
      return 'Envie 1 PDF com a frente e o verso (na mesma página ou em 2 páginas), ou 2 PDFs: um com a frente e outro com o verso.';
    }

    return this.pdfs.length === 1
      ? 'Se este PDF tiver só a frente, adicione o PDF do verso.'
      : 'O 1º PDF deve ter a frente e o 2º, o verso — 1 página em cada.';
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
    return side === 'front' ? 'Frente da CNH (lado da foto)' : 'Verso da CNH';
  }

  selectMethod(method: AwfaceDocumentSource): void {
    this.method = method;
    this.errorMessage = '';
  }

  /** 1.4.0: lê o PDF escolhido (até 2, 5 MB cada); a validação das páginas é feita no servidor. */
  onPdfSelected(event: Event): void {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    input.value = '';
    if (!file || !this.canAddPdf) {
      return;
    }

    if (!/^application\/pdf$/i.test(file.type) && !/\.pdf$/i.test(file.name)) {
      this.errorMessage = 'Escolha um arquivo PDF.';
      return;
    }

    if (file.size > MAX_PDF_BYTES) {
      this.errorMessage = 'O PDF pode ter no máximo 5 MB.';
      return;
    }

    this.errorMessage = '';
    this.readingPdf = true;
    const reader = new FileReader();
    reader.onload = () => {
      this.readingPdf = false;
      this.pdfs = [...this.pdfs, { name: file.name, size: file.size, dataUrl: String(reader.result) }];
    };
    reader.onerror = () => {
      this.readingPdf = false;
      this.errorMessage = 'Não foi possível ler o PDF. Tente novamente.';
    };
    reader.readAsDataURL(file);
  }

  removePdf(index: number): void {
    this.pdfs = this.pdfs.filter((_, position) => position !== index);
    this.errorMessage = '';
  }

  pdfLabel(index: number): string {
    if (this.pdfs.length === 1) {
      return 'Documento';
    }

    return index === 0 ? 'Frente' : 'Verso';
  }

  fileSize(bytes: number): string {
    return bytes >= 1024 * 1024 ? `${(bytes / 1024 / 1024).toFixed(1)} MB` : `${Math.max(1, Math.round(bytes / 1024))} KB`;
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
      const image = await this.resizeToJpeg(file);
      // Sem a câmera guiada, a foto passa pela mesma verificação de qualidade (exceto o enquadramento)
      const issues = await this.qualityIssues(image);
      if (issues.length) {
        this.errorMessage = `${QUALITY_MESSAGES[issues[0]]} Fotografe novamente.`;
        return;
      }

      this.images[side] = image;
    } catch {
      this.errorMessage = 'Não foi possível ler a foto. Tente fotografar novamente.';
    } finally {
      this.processing[side] = false;
    }
  }

  removeImage(side: DocumentSide): void {
    this.images[side] = null;
  }

  /** 1.4.0: abre a câmera guiada para o lado; sem câmera, a tela mostra o seletor de foto. */
  openCamera(side: DocumentSide): void {
    this.errorMessage = '';
    this.cameraSide = side;
  }

  onCameraCaptured(image: string): void {
    if (this.cameraSide) {
      this.images[this.cameraSide] = image;
    }

    this.cameraSide = null;
  }

  onCameraCancelled(): void {
    this.cameraSide = null;
  }

  onCameraUnavailable(reason: string): void {
    this.cameraSide = null;
    this.cameraUnavailable = true;
    this.cameraUnavailableReason = reason;
  }

  send(): void {
    if (!this.canSend || !this.journeyId || !this.documentType) {
      this.errorMessage = this.method === 'PDF'
        ? 'Escolha o tipo de documento e o PDF.'
        : 'Escolha o tipo de documento e fotografe a frente e o verso.';
      return;
    }

    this.step = 'sending';
    this.errorMessage = '';
    const upload = this.method === 'PDF'
      ? this.awfaceService.uploadDocumentPdf(this.journeyId, {
        documentType: this.documentType,
        files: this.pdfs.map(pdf => pdf.dataUrl),
      })
      : this.awfaceService.uploadDocument(this.journeyId, {
        documentType: this.documentType,
        front: this.images.front!,
        back: this.images.back!,
      });

    upload.subscribe({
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
          status: 'FAILED',
          message: 'Prova de vida interrompida. Para assinar, inicie uma nova prova de vida quando estiver com a CNH.',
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
      this.close('O prazo para enviar a CNH terminou', PRAZO_VENCIDO_MENSAGEM, true);
      return;
    }

    if (error.status === 409 && code === 'DOCUMENT_MODE_NOT_ALLOWED') {
      // O Tenant mudou o modo durante a etapa: segue o modo atual
      this.step = 'capture';
      this.applyCaptureMode(error.error?.documentCaptureMode || 'CAMERA');
      this.errorMessage = error.error?.message || '';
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

    if (error.status === 422 && code === 'DOCUMENT_QUALITY') {
      // O servidor refez a verificação e recusou a foto daquele lado: fotografar de novo
      const side = error.error?.side === 'back' ? 'back' : 'front';
      this.images[side] = null;
      this.errorMessage = error.error?.message || 'A foto do documento não ficou legível. Fotografe novamente.';
      return;
    }

    if (error.status === 413) {
      this.errorMessage = 'As fotos ficaram grandes demais. Fotografe novamente.';
      return;
    }

    this.errorMessage = 'Não foi possível enviar agora. Verifique sua conexão e tente novamente.';
  }

  private applyCaptureMode(mode: AwfaceDocumentCaptureMode): void {
    this.captureMode = mode;
    // Com os dois modos, o titular escolhe; com um só, ele já vem definido
    this.method = mode === 'CAMERA_OR_PDF' ? this.method : mode;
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
      this.close('O prazo para enviar a CNH terminou', PRAZO_VENCIDO_MENSAGEM, true);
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
      // 1.5.0: sem a CNH no prazo, a prova de vida é interrompida (como na recusa)
      this.awfaceService.saveCompletionResult({ status: 'FAILED', message });
      this.redirectTimer = setTimeout(() => this.goToCompletion(), 4000);
    }
  }

  private goToCompletion(): void {
    this.router.navigateByUrl('/journey-completion');
  }

  /** Mede a qualidade de uma foto já reduzida (data URL). */
  private qualityIssues(dataUrl: string): Promise<QualityIssue[]> {
    return new Promise((resolve, reject) => {
      const image = new Image();
      image.onload = () => resolve(issuesOf(measureCanvas(image, image.naturalWidth, image.naturalHeight)));
      image.onerror = () => reject(new Error('Imagem inválida'));
      image.src = dataUrl;
    });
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
