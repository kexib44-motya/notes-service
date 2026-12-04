# Проверка через curl

Команды рассчитаны на Bash с `curl` и `jq`. После запуска Docker Compose выполните блок целиком из корня проекта. При изменении опубликованного порта измените `BASE`.

```bash
set -eo pipefail
BASE=http://127.0.0.1:8080/api/v1
EMAIL="notes-$(date +%s)@example.test"
CREDENTIALS=$(jq -nc --arg email "$EMAIL" '{email:$email,password:"Demo-Notes-2026"}')

# Регистрация (201) и вход (200).
curl -fsS -i "$BASE/accounts/register" -H 'Content-Type: application/json' -d "$CREDENTIALS"
TOKEN=$(curl -fsS "$BASE/accounts/login" -H 'Content-Type: application/json' -d "$CREDENTIALS" | jq -er .token)
AUTH="Authorization: Bearer $TOKEN"

# Создание тега и заметки (201).
TAG=$(curl -fsS "$BASE/tags" -H "$AUTH" -H 'Content-Type: application/json' \
  -d '{"name":"Учёба"}' | jq -er .id)
DRAFT=$(jq -nc --arg tag "$TAG" '{title:"План защиты",body:"Проверить запуск и данные.",tagIds:[$tag]}')
NOTE=$(curl -fsS "$BASE/notes" -H "$AUTH" -H 'Content-Type: application/json' \
  -d "$DRAFT" | jq -er .id)

# Чтение и поиск по слову и тегу (200).
curl -fsS -i "$BASE/notes/$NOTE" -H "$AUTH"
curl -fsS -i -G "$BASE/notes" -H "$AUTH" \
  --data-urlencode 'q=защиты' --data-urlencode "tagId=$TAG"

# Пересоздание PostgreSQL с тем же именованным томом.
docker compose ps
docker compose up -d --no-deps --force-recreate --wait db
docker compose ps
curl -fsS -i "$BASE/notes/$NOTE" -H "$AUTH"
```

При последнем запросе ожидается HTTP 200 с теми же `id`, `title`, `body` и `tagIds`. При обновлении заметки отправляйте полный JSON на `PUT /api/v1/notes/{id}`. Удаление через `DELETE /api/v1/notes/{id}` возвращает HTTP 204.
