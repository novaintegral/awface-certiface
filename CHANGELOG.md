# Changelog

Todas as mudanças relevantes do AWFace serão documentadas neste arquivo.

O formato segue [Keep a Changelog](https://keepachangelog.com/pt-BR/1.1.0/)
e o projeto utiliza [Versionamento Semântico](https://semver.org/lang/pt-BR/).

## [Não publicado]

## [1.5.0] - 2026-12-09

### Alterado

- Documento: só a CNH é aceita (física pela câmera ou CNH Digital em PDF; `RG` responde 400). Botão "Arquivo da CNH
  Digital (PDF)".
- "Não estou com o documento agora": a tela deixa claro que a prova de vida será interrompida e não poderá ser
  retomada; não existe mais "Continuar sem o documento". A recusa (`DECLINED`) e o prazo vencido (`TIMEOUT`) interrompem
  a prova de vida da mesma forma: não abrem revisão da Mesa e a conclusão
  informa `FAILED`.
- Risco alto com a Mesa habilitada: pede a CNH e entra na Mesa (`review.purpose = UNBLOCK`); o analista desbloqueia
  para nova tentativa (`action = UNBLOCK`) ou mantém o bloqueio. Migração `202612090001_high_risk_review`.

## [1.4.0] - 2026-12-08

### Adicionado

- Documento com câmera guiada: moldura no formato do cartão, análise ao vivo de foco, luz, reflexo, enquadramento e
  estabilidade, captura automática e recorte na moldura. Sem câmera, a foto do sistema passa pela mesma verificação.
- Verificação da foto no servidor (`422 DOCUMENT_QUALITY`); limites em `Awface:DocumentQuality`. Métricas gravadas na
  jornada e mostradas na Mesa.
- Modo de envio do documento por Tenant (`CAMERA`, `PDF`, `CAMERA_OR_PDF`) e `POST /document/pdf`: 1 página com frente
  e verso, 1 arquivo de 2 páginas ou 2 arquivos de 1 página (até 5 MB, sem senha); cada página vira JPEG para a Mesa
  e o Host. Webhook e `document-image` informam `documentSource` e `documentLayout`.
- Migração `202612080001_document_pdf` (aplicada na subida da API). Dependências: Docnet.Core (PDFium) e SkiaSharp.

## [1.3.3] - 2026-12-08

### Alterado

- Jornada: o médio risco só pede a foto do documento quando a Mesa de Verificação está habilitada no Tenant. Sem a
  Mesa, o webhook sai na hora com `riskLevel = MEDIUM` e o Host trata a nova tentativa. Jornadas
  `LIVENESS_FACE_BUREAU_DOCUMENT` continuam pedindo o documento sempre.

## [1.3.2] - 2026-12-08

### Alterado

- Mesa de Verificação: busca por CPF na fila (`GET /api/awface/review/pending?cpf=`, busca exata; 400 se o CPF
  estiver incompleto); a fila passa a trazer nome e CPF do titular.
- Tela da Mesa em três colunas (fila | evidências | indicadores dos últimos 30 dias), responsiva; cards com o
  resumo legível (nome, CPF, Tenant, data, documento, rodada) sem cortar o texto.

## [1.3.1] - 2026-12-04

### Alterado

- Tela de início da prova de vida (FaceTec v9 e v10): imagem de orientações (fundo neutro, sem acessórios, boa
  iluminação) entre o nome do signatário e o botão; sem a borda azul do quadro; sem o rótulo "Prova de vida" e o
  tipo da jornada; status "Tudo pronto!" e link "Cancelar".

## [1.3.0] - 2026-12-04

### Adicionado

- Mesa de Verificação: com a Mesa habilitada no Tenant (`reviewEnabled`), a jornada aprovada com risco médio
  entra em revisão (`review.status = PENDING` no webhook de conclusão) e o veredito do analista sai no novo evento
  `journey.review_completed` (`APPROVED`/`REJECTED`, ação `RELEASE`/`AUTO_SIGN` quando o Host pede com
  `reviewActionRequired`, analista e justificativa). Todo webhook passa a ter o campo `event`.
- APIs da Mesa: `GET /api/awface/review/pending`, `GET /api/awface/review/{id}` (titular, risco, face e documento;
  acesso auditado), `POST /api/awface/review/{id}/verdict`, `GET /api/awface/review/indicators`; reabertura pelo Host
  em `POST /api/awface/journeys/{id}/review/reopen` (nova rodada com as mesmas evidências; com `round`, a rodada
  aprovada que o Host está reabrindo, a chamada é idempotente).
- Papéis de usuário (`ADMIN`, `SUPERVISOR`, `ANALYST`) com Tenants atribuídos; cadastro em
  `GET|POST /api/awface/admin/users` e tela "Usuários". Usuários existentes ficam `ADMIN`. Cadastro de Tenants e
  variantes passa a exigir `ADMIN`.
- Tela "Mesa de Verificação" no admin: fila por Tenant, evidências, veredito e indicadores.
- Migração `202612040001_verification_desk` (aplicada na subida da API).

- Provedor de biometria por jornada (`provider`, hoje só `CERTIFACE`) e por
  credencial do Tenant.
- Variantes de risco por Tenant e provedor (`awface_risk_variant` /
  `awface_risk_band`): cada score do catálogo do provedor recebe um nível
  `LOW`, `MEDIUM` ou `HIGH`. Tenants novos e existentes recebem as variantes
  `padrao` e `restrito`.
- Administração: `GET /api/awface/admin/providers`,
  `GET /api/awface/admin/tenants/{id}/risk-variants`,
  `PUT|DELETE /api/awface/admin/tenants/{id}/risk-variants/{provider}/{name}`
  (a variante só é aceita se cobrir todos os scores do provedor).
- Lançamento de jornada aceita `provider` e `riskVariant`; as faixas da
  variante são copiadas para a jornada. Configuração ausente ou incompleta
  retorna `422` com `PROVIDER_NOT_CONFIGURED` ou `RISK_VARIANT_NOT_FOUND`.
- Resultado padronizado gravado na jornada (`liveness_result`, `risk_score`,
  `risk_level`) e enviado no webhook: `provider`, `riskVariant`,
  `livenessResult` (`PASSED`, `FAILED`, `SPOOF_SUSPECTED`), `riskLevel`,
  `riskScore` e `documentCaptured`. O conteúdo bruto do provedor continua em
  `result`.
- Migração `202612010001_risk_variants` (aplicada na subida da API).
- Captura de documento quando a prova de vida é aprovada com `riskLevel =
  MEDIUM` (pela variante da jornada) ou na jornada
  `LIVENESS_FACE_BUREAU_DOCUMENT`: a jornada fica em `AWAITING_DOCUMENT` e o webhook é
  retido até o envio do documento (`POST /api/awface/journeys/{id}/document`,
  RG ou CNH, frente e verso), a recusa (`POST .../document/decline`) ou o
  vencimento do prazo do Tenant (`documentCaptureMinutes`, 5 a 60 min, padrão
  15). O webhook sai uma única vez, com `documentCaptured`,
  `documentOutcome` (`CAPTURED`, `DECLINED`, `TIMEOUT`) e `documentType`.
- Fotos do documento criptografadas (AES-256-GCM) no mesmo storage da face;
  Host consulta em `GET /api/awface/journeys/{id}/document-image?side=FRONT|BACK`.
- Migração `202612010002_document_capture` (requer PostgreSQL 12+).
- Tela de documento (`/journey-document`): escolha RG ou CNH, foto de frente e
  verso pela câmera (reduzida para até 1600 px em JPEG no navegador),
  contagem do prazo e opção "Não estou com o documento agora". Retomada pelo
  mesmo link enquanto o prazo estiver aberto.
- Admin: aba "Risco" para editar, criar e excluir variantes por Tenant, e
  prazo do documento na aba "Jornadas".

## [1.1.2] - 2026-10-28

### Corrigido

- Tela em branco em navegadores que já tinham acessado o domínio quando ele
  hospedava outra aplicação Angular com service worker (`ngsw-worker.js`): a
  imagem do frontend passa a publicar um service worker de autodesativação
  (`ngsw-worker.js`, `safety-worker.js`, `worker-basic.min.js`) que limpa os
  caches, se desregistra e recarrega a página.
- Nginx: arquivos estáticos inexistentes retornam 404 em vez do `index.html`;
  `ngsw.json` retorna 404; `index.html` e os service workers não são cacheados;
  cabeçalhos de segurança mantidos nessas rotas (snippet `awface-security-headers.conf`).

## [1.1.1] - 2026-10-28

### Corrigido

- Imagens publicadas também para `linux/arm64`: a 1.1.0 foi gerada apenas para
  `linux/amd64` e a API reiniciava com código 139 em servidores ARM (ex.: AWS Graviton).
  Os Dockerfiles compilam na plataforma do builder e geram a imagem final por arquitetura.
- `deploy/compose-awface.yml` não monta mais `./docker-data/front-html` sobre o
  Nginx: o volume substituía o frontend da imagem e mantinha a versão anterior em produção.

### Alterado

- `scripts/publish.ps1` usa `docker buildx` (builder `awface-builder`) e publica
  manifestos multiplataforma; removido o parâmetro `-SkipBuild`.

## [1.1.0] - 2026-10-27

Release de segurança e confiabilidade (fases 0 e 1 do estudo de código de 27/10/2026).

### Adicionado

- Script `scripts/awface.ps1` (e atalho `awface.cmd`) para iniciar, encerrar,
  reiniciar e acompanhar o ambiente Docker, preparando o `.env` com chaves fortes.
- `AWFACE_WEBHOOK_LOCALHOST_ALIAS` para testes locais com a API em Docker e o
  Host (ex.: Portal) rodando em `localhost` na máquina; comando
  `retry-webhooks` no script para reenviar webhooks pendentes.
- Log de falha do webhook passa a registrar o motivo (ex.: erro de conexão/TLS).
- Script `scripts/publish.ps1` (e atalho `publish.cmd`) para build e push das
  imagens `awface-front` e `awface-api` no Docker Hub, com proteção contra
  publicação de código não commitado e sobrescrita de versões publicadas.

### Segurança (build)

- `.dockerignore` passa a excluir `.env`, `deploy/env` e o storage local de faces.

### Segurança

- Rotas `/api/awface/admin/*` exigem token assinado (HMAC-SHA256) emitido no login;
  administradores persistidos em `awface_admin_user` com senha PBKDF2-SHA256,
  login com limite de 10 tentativas/min por IP e `adminGuard` no frontend.
- Removidos o login de admin local no navegador e as credenciais embutidas nos
  arquivos `environment*.ts`.
- A sessão da jornada devolvida ao navegador não contém mais segredos do Tenant
  (token de integração, senha Certiface, segredo/OAuth do webhook) nem CPF e
  data de nascimento; o admin não recebe mais senhas do provedor nem client secret.
- Endpoints internos da jornada e do SDK exigem `X-AWFace-Journey-Token`.
- CPF, nome, nascimento, senhas Certiface e client secrets OAuth passam a ser
  gravados com AES-256-GCM; `cpf_hash` com HMAC-SHA256. Dados legados (Base64)
  são migrados automaticamente na inicialização.
- A API não inicia fora de `Development` com chaves ausentes, fracas ou de exemplo.
- Webhook ao Tenant assinado (`X-AWFace-Signature`, `X-AWFace-Timestamp`) e
  identificado (`X-AWFace-Event-Id` / `eventId`).
- `.env` e `deploy/env` deixam de ser versionados; `.env.example` sem segredos.
- Postgres e API publicados apenas em `127.0.0.1` por padrão; Nginx com
  cabeçalhos de segurança (CSP em modo report-only) e sem a rota `/webhookliveness`.
- Logs sem data de nascimento, identificador externo e usuário Certiface;
  corpos de erro truncados; retenção configurável (padrão 30 dias).
- Rotação da chave das imagens de face com `AWFACE_FACE_STORAGE_PREVIOUS_ENCRYPTION_KEY`.

### Corrigido

- `codID` desconhecido ou ausente não finaliza mais a jornada como concluída.
- Jornada de outro Tenant retorna `403` (antes gerava erro `500`).
- Payload inválido do SDK retorna `400` em vez de `500`.
- Mensagens com acentuação corrompida na API e na tela de bloqueio.

### Alterado

- Webhook do Tenant entregue por fila persistente (`awface_callback_outbox`) com
  retentativa exponencial (até 10 tentativas) e registro de cada tentativa.
- Submissões repetidas do SDK são deduplicadas (`awface_sdk_request`) e não
  geram nova chamada à Certiface nem webhook duplicado.
- O processamento da submissão continua mesmo se o usuário fechar a aba.
- `/completion` ganhou o estado `DEFERRED` (prova de vida concluída, entrega ao
  Host em retentativa).
- O navegador só repete o envio do SDK em falha de rede, 409, 503 ou 504.
- Erros não tratados retornam ProblemDetails com `traceId`.
- Removida a configuração sem uso `AcceptNonProcessedResultAfterCompleteNotification`.

### Atenção na atualização

- Defina `AWFACE_DATA_ENCRYPTION_KEY` e uma nova `AWFACE_FACE_STORAGE_ENCRYPTION_KEY`
  (veja `docs/on-premise-docker-deploy.md`).
- Troque as senhas que estiveram versionadas (Postgres, administrador e
  credenciais Certiface dos Tenants).
- Hosts devem passar a validar `X-AWFace-Signature` e deduplicar por `eventId`.

## [1.0.0] - 2026-06-25

### Adicionado

- Engines FaceTec V9 e V10 selecionáveis por configuração.
- Persistência do engine e histórico de appkeys por tentativa.
- Fluxo de conclusão assíncrono com polling de cinco segundos.
- Webhook de notificação terminal recebido da Certiface.
- Consulta ao resultado somente após notificação terminal do provedor.
- Webhook de conclusão do Tenant com OAuth2 Client Credentials.
- Persistência criptografada da imagem frontal.
- Deploy on-premise com frontend, API e PostgreSQL em Docker Compose.
- Controle de release SemVer unificado entre frontend, backend e Docker.

[Não publicado]: https://github.com/novaintegral/awface-certiface/compare/v1.3.1...HEAD
[1.3.1]: https://github.com/novaintegral/awface-certiface/compare/v1.3.0...v1.3.1
[1.3.0]: https://github.com/novaintegral/awface-certiface/compare/v1.1.2...v1.3.0
[1.1.2]: https://github.com/novaintegral/awface-certiface/compare/v1.1.1...v1.1.2
[1.1.1]: https://github.com/novaintegral/awface-certiface/compare/v1.1.0...v1.1.1
[1.1.0]: https://github.com/novaintegral/awface-certiface/compare/v1.0.3...v1.1.0
[1.0.0]: https://github.com/novaintegral/awface-certiface/releases/tag/v1.0.0
