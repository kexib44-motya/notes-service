# Сервис заметок

Сервис хранит личные текстовые заметки. После входа пользователь может создавать, читать, редактировать и удалять заметки, назначать им свои теги и искать слова в заголовках и тексте.

## Архитектура

| Сервис | Ответственность | Связи |
|---|---|---|
| `gateway` | Принимает запросы клиента и направляет их по URL | HTTP → Accounts, Notes, Tags |
| `accounts` | Регистрация, вход и проверка сессий. Пароли хранятся в виде хешей, bearer-токены действуют 24 часа | PostgreSQL, схема `accounts` |
| `notes` | CRUD заметок, полнотекстовый поиск и фильтрация по тегу | HTTP → Accounts и Tags, PostgreSQL, схема `notes` |
| `tags` | Создание тегов и выдача списка тегов владельца | HTTP → Accounts, PostgreSQL, схема `tags` |
| `db` | Общий экземпляр PostgreSQL 16 с одной базой `app` | Именованный том `db_data` |

Снаружи доступен Nginx на `127.0.0.1:8080`. Сервисы взаимодействуют по HTTP через Docker-сеть `edge` и подключаются к PostgreSQL по отдельной внутренней сети `app`. При создании заметки с тегами Notes проверяет сессию по HTTP в Accounts, затем сверяет теги со списком владельца из Tags. Каждый сервис работает со своими таблицами. Связи между сервисами выполняются через API.

**Технологии** — C#, ASP.NET Core Minimal API (.NET 8), Npgsql, PostgreSQL 16, Nginx, Docker Compose.

Схема C4 содержит три уровня: контекст системы, контейнеры и компоненты сервиса Notes.

![Три уровня C4 для сервиса заметок](docs/architecture.png)

[Редактируемый исходник diagrams.net](docs/architecture.drawio)

## Запуск

Из корня проекта, с запущенным Docker Desktop в режиме Linux-контейнеров или Docker Engine:

```sh
docker compose up --build -d
docker compose ps
docker compose logs --tail 50 gateway accounts notes tags db
```

У сервисов есть HTTP-проверки готовности `/api/v1/accounts/health`, `/api/v1/notes/health` и `/api/v1/tags/health`. Каждый маршрут проверяет соединение с PostgreSQL.

Если порт устройства 8080 уже занят, задайте, например, `GATEWAY_PORT=8081` в файле `.env` в корне проекта. Для локального запуска предусмотрен демонстрационный пароль PostgreSQL. Чтобы задать свой, укажите `POSTGRES_PASSWORD` в `.env` до первого запуска. Порты, строка подключения и адреса сервисов передаются через переменные окружения.

## Демонстрация

Сценарий состоит из регистрации и входа, создания тега, создания заметки с этим тегом, получения заметки по ID и поиска по тексту и тегу. Затем скрипт пересоздаёт контейнер PostgreSQL с тем же томом `db_data` и получает ту же заметку с тем же токеном. Он выводит `docker compose ps`, HTTP-статусы, ответы и идентификаторы контейнера до и после пересоздания.

Из PowerShell в корне проекта после запуска:

```powershell
pwsh -NoProfile -File ./scripts/verify.ps1 -EvidencePath ./docs/compose-verification.txt
```

В Windows PowerShell 5.1 используйте `powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\verify.ps1 -EvidencePath .\docs\compose-verification.txt`. Скрипт отправляет запросы через `curl` и скрывает ответ входа с токеном. Файл с выводом можно приложить к сдаче.

Для ручной проверки используйте [примеры curl](docs/api-examples.md). В [выводе локальной проверки](docs/verification.txt) зафиксирована работа API с PostgreSQL 16.16.

После демонстрации остановите контейнеры командой `docker compose down`. Именованный том сохранится для следующего запуска.

В Docker Desktop сохранены результаты [сборки и запуска](docs/compose-start.txt) и [проверки API и сохранения данных](docs/compose-verification.txt).

## Предыдущие материалы проекта

- [Исходная идея](project-notes.md)
- [Маршруты API](api-plan.md)
- [Описание работы с Git](docs/git-workflow.md)
