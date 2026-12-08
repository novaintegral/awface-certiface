#!/usr/bin/env bash
# =============================================================================
# awface-monitor.sh - diagnóstico do AWFace e do servidor (Docker + PostgreSQL)
#
# Uso (como root ou usuário no grupo docker, na pasta onde está o docker-compose):
#   ./awface-monitor.sh            painel em tempo real (atualiza a cada 5 s; Ctrl+C sai)
#   ./awface-monitor.sh watch 10   painel em tempo real a cada 10 s
#   ./awface-monitor.sh report     relatório completo único (bom para enviar/anexar)
#
# No modo painel também grava um histórico CSV (uma linha por ciclo) em
#   ./awface-monitor-AAAAMMDD.csv  para comparar antes/depois da lentidão.
#
# Variáveis opcionais: API_URL (padrão http://localhost:${AWFACE_API_PORT:-8101}),
#   API_CT (awface-api), DB_CT (awface-db), FRONT_CT (awface-front).
# Só lê informações: não reinicia nem altera nada.
# =============================================================================
set -u

API_CT="${API_CT:-awface-api}"
DB_CT="${DB_CT:-awface-db}"
FRONT_CT="${FRONT_CT:-awface-front}"
API_URL="${API_URL:-http://localhost:${AWFACE_API_PORT:-8101}}"
CSV="./awface-monitor-$(date +%Y%m%d).csv"

if [ -t 1 ]; then
  R=$'\e[31m'; Y=$'\e[33m'; G=$'\e[32m'; B=$'\e[1m'; N=$'\e[0m'
else
  R=; Y=; G=; B=; N=
fi

have() { command -v "$1" >/dev/null 2>&1; }
hdr()  { printf '\n%s== %s ==%s\n' "$B" "$1" "$N"; }

# Cor por limite: valor, amarelo-a-partir-de, vermelho-a-partir-de
cor() {
  awk -v v="$1" -v w="$2" -v c="$3" 'BEGIN{ if (v+0>=c+0) print "R"; else if (v+0>=w+0) print "Y"; else print "G" }'
}
pinta() { case "$(cor "$1" "$2" "$3")" in R) printf '%s%s%s' "$R" "$1" "$N";; Y) printf '%s%s%s' "$Y" "$1" "$N";; *) printf '%s%s%s' "$G" "$1" "$N";; esac; }

psql_db() {
  docker exec "$DB_CT" sh -c 'psql -U "$POSTGRES_USER" -d "$POSTGRES_DB" -At -F "|" -c "$0"' "$1" 2>/dev/null
}

# ---------------------------------------------------------------- coletas ----

cpu_vmstat() {
  # us sy id wa st (média de 2 s); st alto em t2/t3 = créditos de CPU esgotados
  vmstat 2 2 | tail -1 | awk '{print $13, $14, $15, $16, $17}'
}

mem_info() {
  # total usado disponível swap_total swap_usado (MB)
  free -m | awk '/^Mem:/{t=$2;u=$3;a=$7} /^Swap:/{st=$2;su=$3} END{print t,u,a,st,su}'
}

api_health() {
  # http_code tempo_total_s
  # curl imprime "000 <tempo>" mesmo quando falha a conexão
  curl -s -o /dev/null -m 10 -w '%{http_code} %{time_total}' "$API_URL/health" 2>/dev/null
  return 0
}

ct_stats() {
  docker stats --no-stream --format '{{.Name}}|{{.CPUPerc}}|{{.MemUsage}}|{{.MemPerc}}|{{.NetIO}}|{{.BlockIO}}|{{.PIDs}}' \
    "$API_CT" "$DB_CT" "$FRONT_CT" 2>/dev/null
}

ct_state() {
  for c in "$API_CT" "$DB_CT" "$FRONT_CT"; do
    docker inspect -f '{{.Name}}|{{.State.Status}}|{{if .State.Health}}{{.State.Health.Status}}{{else}}-{{end}}|{{.RestartCount}}|{{.State.StartedAt}}|{{.State.OOMKilled}}' "$c" 2>/dev/null \
      | sed 's#^/##'
  done
}

log_counts() {
  # Ocorrências nos logs da API nos últimos N minutos
  local min="${1:-5}" logs
  logs="$(docker logs --since "${min}m" "$API_CT" 2>&1)"
  printf '%s|%s|%s|%s|%s|%s\n' \
    "$(grep -c '^fail:' <<<"$logs")" \
    "$(grep -c '^warn:' <<<"$logs")" \
    "$(grep -c 'thread pool starvation' <<<"$logs")" \
    "$(grep -ci 'Npgsql.*time\|Timeout during reading\|The operation has timed out' <<<"$logs")" \
    "$(grep -c 'Webhook do Tenant não entregue' <<<"$logs")" \
    "$(grep -c 'OutOfMemory' <<<"$logs")"
}

db_numbers() {
  # conexões_total|ativas|aguardando_lock|consulta_mais_longa_s|outbox_pendente|outbox_falha
  psql_db "select
     (select count(*) from pg_stat_activity),
     (select count(*) from pg_stat_activity where state='active'),
     (select count(*) from pg_stat_activity where wait_event_type='Lock'),
     (select coalesce(round(extract(epoch from max(now()-query_start)))::int,0) from pg_stat_activity where state='active' and pid<>pg_backend_pid()),
     (select count(*) from awface_callback_outbox where status in ('PENDING','SENDING')),
     (select count(*) from awface_callback_outbox where status='FAILED')"
}

# ------------------------------------------------------------------ painel ---

painel() {
  local intervalo="${1:-5}"
  [ -f "$CSV" ] || echo "data_hora,load1,cpu_us,cpu_sy,cpu_wa,cpu_st,mem_usada_mb,mem_disp_mb,swap_usada_mb,disco_raiz_pct,api_http,api_tempo_s,api_cpu,api_mem,db_cpu,db_mem,db_conexoes,db_ativas,db_lock,db_mais_longa_s,outbox_pendente,fail_5min,starvation_5min,npgsql_timeout_5min,webhook_408_5min" > "$CSV"
  trap 'printf "\n%sHistórico em %s%s\n" "$B" "$CSV" "$N"; exit 0' INT TERM

  while true; do
    local agora load cpu mem disco hp st lc db
    agora="$(date '+%Y-%m-%d %H:%M:%S')"
    load="$(cut -d' ' -f1-3 /proc/loadavg)"
    read -r us sy id wa stl <<<"$(cpu_vmstat)"
    read -r mt mu ma swt swu <<<"$(mem_info)"
    disco="$(df -P / | awk 'NR==2{gsub("%","",$5); print $5}')"
    read -r hcode htime <<<"$(api_health)"
    st="$(ct_stats)"
    IFS='|' read -r lfail lwarn lstarv lnpg l408 loom <<<"$(log_counts 5)"
    IFS='|' read -r dbc dba dbl dblong obp obf <<<"$(db_numbers)"
    local ncpu; ncpu="$(nproc)"

    clear
    printf '%sAWFace - monitor%s  %s   (atualiza a cada %ss, Ctrl+C sai)   %s\n' "$B" "$N" "$agora" "$intervalo" "$(hostname)"

    hdr "Servidor ($ncpu vCPU)"
    printf 'Load (1/5/15 min): %s   ' "$load"
    printf '[acima de %s = fila de CPU]\n' "$ncpu"
    printf 'CPU: usuário %s%%  sistema %s%%  ocioso %s%%  espera disco %s%%  roubada(steal) %s%%\n' \
      "$us" "$sy" "$id" "$(pinta "${wa:-0}" 10 30)" "$(pinta "${stl:-0}" 10 30)"
    local mpct=$(( mt>0 ? 100 - ma*100/mt : 0 ))
    printf 'Memória: %s/%s MB usados (%s%% ocupada), %s MB disponíveis   Swap: %s/%s MB\n' \
      "$mu" "$mt" "$(pinta "$mpct" 80 90)" "$ma" "$(pinta "${swu:-0}" 1 200)" "$swt"
    printf 'Disco /: %s%% usado\n' "$(pinta "$disco" 80 90)"

    hdr "API"
    local hstat; [ "$hcode" = "200" ] && hstat="${G}OK${N}" || hstat="${R}FALHA ($hcode)${N}"
    printf '/health: %s em %ss   ' "$hstat" "$(pinta "$htime" 1 3)"
    printf 'Logs 5 min: fail %s | warn %s | thread starvation %s | timeout banco %s | webhook não entregue %s | OOM %s\n' \
      "$(pinta "${lfail:-0}" 1 5)" "${lwarn:-0}" "$(pinta "${lstarv:-0}" 1 3)" "$(pinta "${lnpg:-0}" 1 3)" "$(pinta "${l408:-0}" 1 5)" "$(pinta "${loom:-0}" 1 1)"

    hdr "Containers"
    printf '%-14s %-8s %-22s %-7s %-20s %-20s %s\n' NOME CPU MEMÓRIA MEM% REDE DISCO PIDS
    while IFS='|' read -r n c m mp net blk pids; do
      [ -n "$n" ] && printf '%-14s %-8s %-22s %-7s %-20s %-20s %s\n' "$n" "$c" "$m" "$mp" "$net" "$blk" "$pids"
    done <<<"$st"
    while IFS='|' read -r n s h rc sa oom; do
      [ -z "$n" ] && continue
      local ss="$s"; [ "$s" != "running" ] && ss="${R}$s${N}"
      local oo=""; [ "$oom" = "true" ] && oo="  ${R}FOI MORTO POR FALTA DE MEMÓRIA (OOM)${N}"
      printf '  %-14s estado %s  saúde %s  reinícios %s  desde %s%s\n' "$n" "$ss" "$h" "$(pinta "$rc" 1 3)" "${sa%%.*}" "$oo"
    done <<<"$(ct_state)"

    hdr "PostgreSQL"
    if [ -n "${dbc:-}" ]; then
      printf 'Conexões %s (ativas %s, esperando lock %s)   consulta ativa mais longa %ss   webhooks na fila %s   webhooks esgotados %s\n' \
        "$dbc" "$dba" "$(pinta "$dbl" 1 3)" "$(pinta "$dblong" 5 30)" "$(pinta "$obp" 10 50)" "$obf"
    else
      printf '%sSem resposta do banco (container %s)%s\n' "$R" "$DB_CT" "$N"
    fi

    hdr "Processos que mais consomem (servidor)"
    ps -eo pid,pcpu,pmem,rss,etime,comm --sort=-pcpu | head -6 | awk 'NR==1{print; next}{printf "%-7s %-5s %-5s %-8s %-12s %s\n",$1,$2,$3,int($4/1024)"MB",$5,$6}'

    # Histórico
    local apicpu apimem dbcpu dbmem
    apicpu="$(grep "^$API_CT|" <<<"$st" | cut -d'|' -f2)"; apimem="$(grep "^$API_CT|" <<<"$st" | cut -d'|' -f4)"
    dbcpu="$(grep "^$DB_CT|" <<<"$st" | cut -d'|' -f2)";   dbmem="$(grep "^$DB_CT|" <<<"$st" | cut -d'|' -f4)"
    echo "$agora,$(cut -d' ' -f1 /proc/loadavg),$us,$sy,$wa,$stl,$mu,$ma,$swu,$disco,$hcode,$htime,$apicpu,$apimem,$dbcpu,$dbmem,${dbc:-},${dba:-},${dbl:-},${dblong:-},${obp:-},${lfail:-},${lstarv:-},${lnpg:-},${l408:-}" >> "$CSV"

    printf '\n%sLegenda:%s verde normal, %samarelo%s atenção, %svermelho%s problema. Steal alto em instância t2/t3 = créditos de CPU esgotados (ver CloudWatch CPUCreditBalance).\n' "$B" "$N" "$Y" "$N" "$R" "$N"
    sleep "$intervalo"
  done
}

# --------------------------------------------------------------- relatório ---

relatorio() {
  echo "${B}AWFace - relatório de diagnóstico${N}  $(date '+%Y-%m-%d %H:%M:%S %Z')  host $(hostname)"

  hdr "Sistema"
  uname -a; echo "Ligado desde: $(uptime -s)  ($(uptime -p))"
  echo "vCPUs: $(nproc)   Load: $(cat /proc/loadavg)"
  [ -r /sys/devices/virtual/dmi/id/product_name ] && echo "Instância: $(cat /sys/devices/virtual/dmi/id/product_name 2>/dev/null)"

  hdr "CPU (vmstat 1 s x 5; colunas wa = espera de disco, st = CPU roubada/créditos)"
  vmstat 1 5

  hdr "Memória e swap"
  free -m
  hdr "Disco"
  df -hP | grep -v -E 'tmpfs|overlay|udev'
  echo; df -iP / | tail -1 | awk '{print "Inodes /: " $5 " usados"}'
  if have iostat; then hdr "E/S de disco (iostat)"; iostat -x 1 2 | tail -n +4; fi

  hdr "Eventos de falta de memória (OOM) e erros do kernel - últimos 2 dias"
  if have journalctl; then
    journalctl -k --since "2 days ago" --no-pager 2>/dev/null | grep -i -E 'out of memory|oom-kill|killed process|hung task|blocked for more than' | tail -20 || true
  else
    dmesg -T 2>/dev/null | grep -i -E 'out of memory|oom-kill|killed process' | tail -20
  fi
  echo "(vazio = nenhum evento)"

  hdr "Processos (top 15 por CPU)"
  ps -eo pid,user,pcpu,pmem,rss,etime,comm --sort=-pcpu | head -16
  hdr "Processos (top 10 por memória)"
  ps -eo pid,user,pcpu,pmem,rss,etime,comm --sort=-rss | head -11

  hdr "Docker"
  docker version --format 'Docker {{.Server.Version}}' 2>/dev/null
  docker ps -a --format 'table {{.Names}}\t{{.Status}}\t{{.Image}}'
  echo; ct_state | awk -F'|' 'BEGIN{print "container | estado | saúde | reinícios | iniciado | OOMKilled"}{print}'
  echo; docker stats --no-stream
  echo; docker system df 2>/dev/null

  hdr "API /health"
  curl -s -m 10 -w '\nHTTP %{http_code} em %{time_total}s\n' "$API_URL/health" || echo "Sem resposta de $API_URL/health"
  echo "Variáveis de memória/GC do .NET na API:"
  docker exec "$API_CT" sh -c 'env | grep -E "^DOTNET_|^ASPNETCORE_ENVIRONMENT|^COMPlus_" || echo "(nenhuma)"' 2>/dev/null

  hdr "Logs da API - contagens"
  for m in 5 60 1440; do
    IFS='|' read -r a b c d e f <<<"$(log_counts "$m")"
    printf 'Últimos %5s min: fail %s | warn %s | thread starvation %s | timeout banco %s | webhook não entregue %s | OOM %s\n' "$m" "$a" "$b" "$c" "$d" "$e" "$f"
  done
  hdr "Logs da API - últimas 40 linhas de fail/warn (60 min)"
  docker logs --since 60m "$API_CT" 2>&1 | grep -A1 -E '^(fail|warn):' | grep -v '^--' | tail -40

  hdr "PostgreSQL"
  psql_db "select 'versão', version()" | cut -c1-120
  psql_db "select 'tamanho do banco', pg_size_pretty(pg_database_size(current_database()))"
  psql_db "select 'conexões máx.', setting from pg_settings where name='max_connections'"
  psql_db "select 'shared_buffers', setting||unit from pg_settings where name='shared_buffers'"
  echo; echo "Conexões por estado:"
  psql_db "select coalesce(state,'(sem estado)'), count(*) from pg_stat_activity group by 1 order by 2 desc"
  echo; echo "Consultas ativas há mais de 2 s:"
  psql_db "select pid, round(extract(epoch from now()-query_start))||'s', wait_event_type||':'||coalesce(wait_event,''), left(regexp_replace(query,'\s+',' ','g'),150) from pg_stat_activity where state='active' and now()-query_start > interval '2 seconds' and pid<>pg_backend_pid() order by query_start" || true
  echo; echo "Bloqueios (quem espera por quem):"
  psql_db "select bl.pid as esperando, ka.pid as bloqueando, left(regexp_replace(ka.query,'\s+',' ','g'),120) from pg_locks bl join pg_locks kl on kl.locktype=bl.locktype and kl.database is not distinct from bl.database and kl.relation is not distinct from bl.relation and kl.pid<>bl.pid and kl.granted join pg_stat_activity ka on ka.pid=kl.pid where not bl.granted" || true
  echo; echo "10 maiores tabelas:"
  psql_db "select relname, pg_size_pretty(pg_total_relation_size(relid)), n_live_tup, n_dead_tup, coalesce(to_char(last_autovacuum,'DD/MM HH24:MI'),'-') from pg_stat_user_tables order by pg_total_relation_size(relid) desc limit 10"
  echo; echo "Fila de webhooks (outbox) por status:"
  psql_db "select status, count(*), coalesce(to_char(min(next_attempt_at),'DD/MM HH24:MI'),'-') from awface_callback_outbox group by 1 order by 1"
  echo; echo "Jornadas criadas por hora (últimas 6 h):"
  psql_db "select to_char(date_trunc('hour',created_at),'DD/MM HH24:00'), count(*) from awface_liveness_journey where created_at > now()-interval '6 hours' group by 1 order by 1" || true

  hdr "Rede"
  if have ss; then
    echo "Conexões TCP por estado:"; ss -tan | awk 'NR>1{print $1}' | sort | uniq -c | sort -rn
    echo; echo "Conexões estabelecidas por IP remoto (top 10):"
    ss -tn state established | awk 'NR>1{split($4,a,":"); print a[1]}' | sort | uniq -c | sort -rn | head -10
  fi

  echo; echo "${B}Fim do relatório.${N} Para enviar: ./awface-monitor.sh report > diagnostico.txt 2>&1"
}

# ------------------------------------------------------------------ início ---

have docker || { echo "docker não encontrado"; exit 1; }
have vmstat || { echo "vmstat não encontrado (apt install procps)"; exit 1; }

case "${1:-watch}" in
  report|relatorio) relatorio ;;
  watch|painel)     painel "${2:-5}" ;;
  *) echo "Uso: $0 [watch [segundos] | report]"; exit 1 ;;
esac
