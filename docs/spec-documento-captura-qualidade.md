# AWFace — Captura do documento: enquadramento, qualidade e envio em PDF

Status: fases 1 e 2 implementadas em 08/12/2026 (sem commit; falta teste em aparelho real) · Projeto: AWFace (`develop`) · Versão alvo: 1.4.0

## Contexto

A etapa de documento (1.2.0) usa o seletor de arquivo nativo do celular e só reduz a imagem. O servidor aceita qualquer
JPEG/PNG de até 6 MB. Chegam fotos fora de foco, fora do enquadramento, escuras e com reflexo, o que atrapalha a Mesa
de Verificação.

**Premissa:** o AWFace opera exclusivamente no celular, pelo navegador padrão (Chrome/Android e Safari/iOS).
Não há caso de uso em desktop.

## Decisões

| # | Decisão |
|---|---|
| D1 | Recorte por **moldura fixa** (sem detecção automática das bordas nesta versão). |
| D2 | Foto reprovada na qualidade **bloqueia** o envio: o usuário fotografa de novo (ou recusa / perde o prazo). Sem "enviar mesmo assim". |
| D3 | PDF aceito como **1 página com as duas faces**, **1 arquivo com 2 páginas** (frente e verso) ou **2 arquivos de 1 página**. |
| D4 | OCR / leitura dos dados fica para depois. |
| D5 | Modo de envio configurável por Tenant: `CAMERA`, `PDF` ou `CAMERA_OR_PDF` (padrão `CAMERA`, o comportamento atual). |

## Fase 1 — Modo por Tenant e envio em PDF

### Tenant
- Nova coluna `document_capture_mode` (`CAMERA` | `PDF` | `CAMERA_OR_PDF`, padrão `CAMERA`).
- Cadastro do Tenant no admin: campo "Modo do documento".

### Jornada
- Novas colunas: `document_source` (`CAMERA` | `PDF`) e `document_layout` (`FRONT_BACK` | `SINGLE_PAGE`).
- O status da jornada em `AWAITING_DOCUMENT` informa `documentCaptureMode` para a tela escolher o que oferecer.

### API
- `POST /api/awface/journeys/{id}/document` (fotos): passa a recusar com 409 `DOCUMENT_MODE_NOT_ALLOWED` quando o Tenant é `PDF`.
- **Novo** `POST /api/awface/journeys/{id}/document/pdf` — `{ documentType, files: [base64, base64?] }`:
  - cada arquivo: assinatura `%PDF`, até 5 MB, sem senha, abre no PDFium;
  - combinações aceitas (D3): 1 arquivo × 1 página → `SINGLE_PAGE`; 1 arquivo × 2 páginas → frente/verso;
    2 arquivos × 1 página → frente/verso. Qualquer outra → 400 com o motivo;
  - recusa com 409 `DOCUMENT_MODE_NOT_ALLOWED` quando o Tenant é `CAMERA`.
- Cada página é convertida em JPEG (lado maior até 2000 px) e gravada como `DOCUMENT_FRONT` / `DOCUMENT_BACK`;
  os PDFs originais ficam guardados como `DOCUMENT_PDF_1` / `DOCUMENT_PDF_2` (criptografados, como as fotos).
  Assim a API do Host (`document-image`) e a Mesa continuam recebendo imagens.
- `document-image` e o webhook (bloco do documento) passam a informar `source` e `layout`.
  Em `SINGLE_PAGE`, `side=BACK` responde 404 (a frente contém as duas faces).

### Telas
- Etapa de documento: no modo `PDF`, seletor de arquivo PDF (1 ou 2); no modo `CAMERA_OR_PDF`, o usuário escolhe.
- Mesa: indica "Enviado em PDF" e "Frente e verso na mesma página".

### Bibliotecas
- **Docnet.Core 2.6.0** (PDFium, MIT/BSD) para abrir e renderizar o PDF; **SkiaSharp 4.153.1** +
  `SkiaSharp.NativeAssets.Linux.NoDependencies` (MIT) para codificar o JPEG (e, na fase 2, decodificar e medir as fotos).
- Imagem Docker: +~30 MB (bibliotecas nativas). Renderização de uma página: ~15 MB de memória, por pouco tempo.

## Fase 2 — Captura guiada pela câmera

### Tela (celular)
- Câmera traseira ao vivo (`getUserMedia`, `facingMode: environment`, `playsinline`), uma moldura por face no formato
  do cartão (proporção 1,586 — CNH e RG novo; o RG antigo cabe com folga).
- Análise ~6 vezes por segundo, em uma cópia reduzida da área da moldura:
  - **Foco**: variância do Laplaciano;
  - **Iluminação**: média e desvio da luminância (escuro, estourado, sem contraste);
  - **Reflexo**: proporção de pixels estourados (≥ 245);
  - **Enquadramento**: bordas fortes nas quatro faixas junto à moldura (documento encaixado, nem longe nem cortado);
  - **Estabilidade**: pouca diferença entre quadros seguidos.
- Mensagens: "Encaixe o documento na moldura", "Aproxime", "Segure firme", "Há reflexo, incline um pouco", "Pouca luz".
- **Captura automática** com todos os critérios bons por ~1 s; botão manual depois de alguns segundos (a foto manual
  também passa pela verificação).
- Recorte na moldura, a partir do quadro em resolução cheia, JPEG com 1600 px de largura.
- Sem câmera ou permissão negada (ex.: navegador embutido de app): volta ao seletor de arquivo, com a mesma verificação
  de qualidade (sem a de enquadramento).

### Servidor
- Ao receber a foto, refaz as medições (SkiaSharp): resolução mínima, foco, iluminação e reflexo.
- Reprovada: 422 `DOCUMENT_QUALITY` com `side` e `reasons` (`LOW_RESOLUTION`, `BLURRY`, `DARK`, `OVEREXPOSED`,
  `LOW_CONTRAST`, `GLARE`); a tela pede nova foto daquele lado (D2).
- Limiares do servidor um pouco mais tolerantes que os da tela, para não reprovar o que a tela aprovou.
- Métricas gravadas na jornada (`document_quality` jsonb) e mostradas na Mesa.

## Implementação (08/12/2026)
- Backend: `DocumentPdfConverter` (Docnet.Core + SkiaSharp), `DocumentQualityAnalyzer`, `POST /document/pdf`,
  422 `DOCUMENT_QUALITY` no `POST /document`, migração `202612080001_document_pdf`, coluna `document_quality`.
- Front: `DocumentCameraComponent` (câmera guiada) e `document-quality.ts` (mesmas contas do servidor, conferidas
  número a número); escolha Foto/PDF na etapa; modo no cadastro do Tenant; Mesa mostra origem, página única e medidas.
- Resolução mínima no servidor ficou só contra miniaturas (480×300): a foto é o recorte da moldura e o usuário não
  consegue aumentá-la. Legibilidade cobrada pela nitidez.
- Limites (cinza, 320 px): tela nitidez ≥ 90, luz 70–205, contraste ≥ 25, reflexo ≤ 1,5%; servidor nitidez ≥ 60,
  luz 55–220, contraste ≥ 18, reflexo ≤ 3% (configuráveis em `Awface:DocumentQuality`). **Calibrar com fotos reais**
  (as métricas ficam gravadas na jornada).
- PDF escaneado não passa pela verificação de qualidade (a página inteira não serve para medir nitidez do documento).

## Fase 3 — Depois
- Detecção automática das bordas e correção de perspectiva.
- OCR / legibilidade dos dados (D4).

## Fora do escopo
- Validação da assinatura digital da CNH-e.
- Uso em desktop.
