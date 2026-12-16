# Лабораторная работа: «Каталог товаров с гибридным хранением (PostgreSQL + JSONB) и кэшированием в Redis»

**Приложение:** AvaloniaUI (MVVM), C# (.NET 8+), Npgsql, StackExchange.Redis.
**Инфраструктура:** PostgreSQL и Redis поднимаются через Docker Compose.

---

## Цель работы

1. Настроить локальную инфраструктуру из двух сервисов (PostgreSQL и Redis) с помощью Docker Compose.
2. Освоить гибридную модель данных: часть полей таблицы — обычные типизированные столбцы, часть — изменяющиеся атрибуты в столбце `JSONB`.
3. Реализовать кэширование чтения через Redis по схеме cache-aside с TTL и инвалидацией по версии.
4. Построить десктопное приложение на AvaloniaUI по шаблону MVVM.

---

## Общая теория

### 1. Гибридная модель данных: реляционная + документная

Классическая реляционная схема требует заранее известного набора столбцов. Но в реальных предметных областях (каталог товаров, карточки пациентов, объявления) у сущностей одной таблицы бывают **разные наборы характеристик**:

- у ноутбука — процессор, объём памяти, диагональ;
- у кроссовок — размер, цвет, материал;
- у кофемашины — мощность, давление, система капсул.

Есть три подхода:

| Подход | Суть | Плюсы | Минусы |
|---|---|---|---|
| Широкая таблица | Много столбцов под все возможные атрибуты | Простые запросы | Много `NULL`, изменение схемы под каждый новый атрибут |
| EAV (entity–attribute–value) | Отдельная таблица «сущность–атрибут–значение» | Гибко | Много соединений (JOIN), сложные запросы, медленно |
| **Гибрид (реляция + JSONB)** | Стабильные поля — столбцы, переменные — один `JSONB`-столбец | Гибко, быстро, один JOIN, индексируется | Внутри JSON нет строгой типизации, нужны проверки |

Гибридный режим означает: **структурированные, часто фильтруемые и агрегируемые данные** (название, категория, цена, дата) хранятся в обычных столбцах, а **разреженные и меняющиеся характеристики** — в `JSONB`-столбце `attributes`. При этом по JSON можно строить индексы и выполнять запросы почти так же удобно, как по столбцам. Если какой-то ключ из JSON начинает использоваться постоянно (например, по нему часто ищут и сортируют), его по мере развития системы «выносят» в обычный столбец — это называется нормализацией по мере необходимости.

### 2. JSONB в PostgreSQL

PostgreSQL имеет два JSON-типа: `json` (хранит исходный текст) и `jsonb` (хранит разобранное бинарное представление). Для рабочих задач почти всегда выбирают `jsonb`: он компактнее, поддерживает индексы (GIN), перестановку ключей и быстрые операторы.

Основные операторы:

- `->` — получить элемент JSON по ключу/индексу (возвращает JSON);
- `->>` — получить значение как `text`;
- `#>` / `#>>` — то же по пути `'{a,b}'`;
- `@>` — «содержит» (левый JSON содержит правый как подмножество);
- `<@` — обратное включение;
- `?`, `?|`, `?&` — проверка наличия ключа / любого из ключей / всех ключей;
- `#-` — удалить ключ по пути.

Примеры:

```sql
SELECT attributes ->> 'cpu' FROM products;                 -- текст значения
SELECT * FROM products WHERE attributes @> '{"ram_gb": 16}'; -- содержит пару ключ-значение
SELECT * FROM products WHERE attributes ? 'waterproof';     -- есть ключ
SELECT attributes -> 'ports' FROM products;                 -- JSON-массив
```

Индексы:

- `GIN (attributes)` ускоряет `@>`, `?`, `?|`, `?&`;
- `GIN (attributes jsonb_path_ops)` — компактнее, но только для `@>`.

Функции `jsonb_each`, `jsonb_array_elements`, `jsonb_set`, `jsonb_path_query` позволяют работать с JSON как с коллекцией.

### 3. Кэширование и Redis

Redis — хранилище «ключ–значение» в памяти. Типичные сценарии: кэш, сессии, счётчики, очереди. Для нас важны команды `GET`, `SET` с TTL (`EX`), `INCR`, `DEL`, `KEYS`/`SCAN`, `TTL`.

Схема **cache-aside** (lazy loading):

1. Приложение ищет данные в кэше по ключу.
2. При попадании (hit) — возвращает их без обращения к БД.
3. При промахе (miss) — читает из БД, кладёт в кэш с TTL и возвращает.

Проблема — **согласованность**: после изменения данных в БД кэш нужно инвалидировать. Способы:

- удалить конкретные ключи (`DEL`) — просто, но легко забыть ключ или ошибиться с шаблоном;
- **версионирование ключей**: в Redis хранится счётчик версии коллекции (`INCR` при каждой записи), а ключ кэша включает версию: `products:v3:category:Электроника`. После записи версия увеличивается, и все старые ключи перестают использоваться, пока не истечёт их TTL. Это надёжно и не требует перебора ключей.

TTL защищает от «залипания» устаревших данных и от бесконечного роста памяти. Сериализация — обычно JSON (System.Text.Json).

### 4. Docker и Docker Compose

Docker-контейнер — изолированный процесс с собственной файловой системой. Образ — шаблон контейнера. Данные, которые должны пережить пересоздание контейнера, выносят в **тома** (volumes). Сервисы общаются по внутренней сети Compose по именам сервисов (`postgres`, `redis`), а наружу публикуются через `ports`.

`docker-compose.yml` описывает несколько сервисов, их образы, переменные окружения, тома, сети и проверки готовности `healthcheck`. Официальный образ PostgreSQL при **первом** запуске с пустым томом выполняет SQL-скрипты из каталога `/docker-entrypoint-initdb.d/`. Поэтому схему и начальные данные удобно положить туда файлом `init.sql`.

Команды: `docker compose up -d` (запуск в фоне), `docker compose ps`, `docker compose logs`, `docker compose down` (остановка; с `-v` — вместе с томами).

### 5. AvaloniaUI и MVVM

Avalonia — кроссплатформенный UI-фреймворк для .NET, аналог WPF, использующий XAML. Архитектурный шаблон **MVVM** разделяет приложение на слои:

- **Model** — данные и бизнес-сущности;
- **View** — разметка XAML, не содержит логики;
- **ViewModel** — состояние экрана и команды; с View связывается через **data binding**;
- **Services** — доступ к БД, кэшу, внешним API.

Ключевые понятия:

- `DataContext` — объект, к которому привязываются элементы View; у окна это ViewModel.
- **Привязка** `{Binding Property}` — синхронизация свойства UI и свойства ViewModel (одно- и двусторонняя).
- `ObservableObject` (из `CommunityToolkit.Mvvm`) — базовый класс с `INotifyPropertyChanged`, чтобы UI узнавал об изменениях.
- `ObservableCollection<T>` — коллекция, уведомляющая UI о добавлении/удалении элементов.
- **Команды** `ICommand`: атрибут `[RelayCommand]` генерирует команду из метода ViewModel; кнопка вызывает её через `Command="{Binding ...}"`.
- **Compiled bindings** (`x:DataType`) — привязки проверяются компилятором.
- UI работает в одном потоке; длительные операции (сеть, БД) выполняются асинхронно, а `await` возвращает управление в UI-поток.

### 6. Npgsql и StackExchange.Redis

- `NpgsqlDataSource` — рекомендуемый в Npgsql 8 способ: пул соединений создаётся один раз, соединения берутся через `OpenConnectionAsync`.
- Параметры запросов передаются только через `Parameters` (защита от SQL-инъекций); для `jsonb` используется тип `NpgsqlDbType.Jsonb`.
- `ConnectionMultiplexer` (StackExchange.Redis) — потокобезопасный и тяжёлый объект, создаётся один раз на приложение; `IDatabase` — лёгкая обёртка над командами.

---

## Постановка задачи

Разработать приложение «Каталог товаров» со следующим функционалом:

- просмотр товаров (всех или выбранной категории);
- добавление товара с произвольным набором характеристик (JSON-объект);
- удаление товара;
- поиск товаров по значению динамического атрибута (например, `ram_gb = 16`);
- кэширование чтения списков в Redis и инвалидация кэша при изменении данных.

Структура таблицы `products` — **гибридная**:

- обычные столбцы: `id`, `name`, `category`, `price`, `created_at`;
- изменяющиеся поля: `attributes JSONB` (набор ключей зависит от категории товара).

Архитектура приложения: `Views` → `ViewModels` → `Services` (`ProductService`, `ProductRepository`, `RedisCacheService`) → PostgreSQL / Redis.

---

## Порядок выполнения и сдачи: форк и запрос на слияние

### Теория

**Репозиторий-исходник (upstream).** Преподаватель публикует заготовку лабораторной в своём репозитории на Git-хостинге (GitHub, GitLab, Gitea и др.). У студентов нет прав на запись в этот репозиторий, поэтому работать напрямую в нём нельзя.

**Форк (fork)** — это собственная копия репозитория-исходника в аккаунте студента на том же хостинге. Форк создаётся кнопкой «Fork» на странице репозитория и представляет собой отдельный репозиторий со своей историей и правами доступа: студент может свободно коммитить и пушить в него, не затрагивая исходный репозиторий. При этом хостинг хранит связь форка с оригиналом: изменения из исходного репозитория можно подтягивать в форк, а изменения из форка — предлагать в исходный репозиторий.

**Удалённые репозитории (remotes).** После клонирования форка (`git clone`) в локальной копии появляется удалённый репозиторий `origin`, указывающий на форк. Чтобы получать обновления из репозитория преподавателя, добавляют второй удалённый репозиторий — `upstream`, указывающий на исходный репозиторий.

**Ветка (branch).** Работу выполняют не в основной ветке форка (`main`/`master`), а в отдельной ветке под конкретную задачу, например `lab/ivanov-pg-redis`. Это позволяет держать основную ветку чистой и при необходимости вести несколько работ параллельно.

**Запрос на слияние (Pull Request в GitHub, Merge Request в GitLab)** — это предложение влить изменения из ветки форка в основную ветку репозитория преподавателя. Запрос содержит список коммитов и различия (diff), описание работы и обсуждение: преподаватель оставляет замечания, студент отвечает и вносит исправления, после чего запрос принимается (сливается) или отклоняется. Ключевое свойство: все новые коммиты, отправленные в ту же ветку форка, автоматически появляются в уже открытом запросе на слияние — открывать новый запрос не нужно.

**Правила работы:**

- не пытаться пушить напрямую в репозиторий преподавателя — прав на запись там нет;
- не коммитить в репозиторий каталоги сборки (`bin/`, `obj/`), файлы IDE (`.vs/`, `.idea/`), временные файлы;
- не коммитить пароли, токены и реальные строки подключения к внешним сервисам (в лабораторной используются только локальные учебные значения);
- коммиты делать осмысленными, небольшими, с понятным сообщением;
- перед открытием запроса на слияние синхронизировать свою ветку с актуальным состоянием `upstream`.

**Шаблоны `dotnet new`.** В состав .NET SDK входят шаблоны служебных файлов репозитория: `gitignore`, `gitattributes` и `editorconfig`. Они создаются командами `dotnet new gitignore`, `dotnet new gitattributes` и `dotnet new editorconfig` и дают актуальные для .NET наборы правил, поддерживаемые SDK, вместо копирования устаревших файлов из примеров. Эти файлы являются частью проекта и коммитятся вместе с ним.

- **`.gitignore`** перечисляет шаблоны путей, которые Git не должен отслеживать: каталоги сборки (`bin/`, `obj/`), файлы IDE, локальные пользовательские настройки.
- **`.gitattributes`** задаёт правила нормализации переводов строк (`text=auto`), поведение diff и merge для отдельных типов файлов; благодаря ему файлы с разными окончаниями строк не создают ложных изменений.
- **`.editorconfig`** описывает стиль кода (отступы, кодировка, переводы строк, стиль именования для C#). Его читают IDE и анализаторы, а `dotnet format` использует при форматировании, поэтому единый стиль сохраняется у всех участников.

### Действия

1. Откройте страницу репозитория преподавателя на GitHub и нажмите **Fork**, создав форк в своём аккаунте.

2. Клонируйте **свой форк** и добавьте ссылку на исходный репозиторий:

```powershell
git clone https://github.com/<преподаватель>/lab-postgres-redis-avalonia.git
cd lab-postgres-redis-avalonia
git remote add upstream https://github.com/<преподаватель>/lab-postgres-redis-avalonia.git
git remote -v
```

В выводе `origin` должен указывать на ваш форк (например, `https://github.com/<ваш-логин>/lab-postgres-redis-avalonia.git`), а `upstream` — на репозиторий преподавателя.

3. Создайте рабочую ветку от основной ветки:

```powershell
git switch main
git pull
git switch -c lab/ivanov-pg-redis
```

4. Находясь в корне клонированного репозитория, создайте служебные файлы шаблонами SDK:

```powershell
dotnet new gitignore
dotnet new gitattributes
dotnet new editorconfig
```

Проверьте, что файлы `.gitignore`, `.gitattributes` и `.editorconfig` появились в корне репозитория, и закоммитьте их:

```powershell
git add .gitignore .gitattributes .editorconfig
git commit -m "chore: добавить gitignore, gitattributes и editorconfig"
```

Ручное создание и копирование этих файлов из других проектов не используется: состав правил должен соответствовать текущей версии .NET SDK и быть воспроизводимым командой `dotnet new`.

5. Все шаги лабораторной (Docker Compose, схема `init.sql`, проект Avalonia, CPM, Cake) выполняйте в этой ветке, размещая файлы в корне клонированного репозитория. После каждого логического этапа фиксируйте изменения:

```powershell
git status
git add .
git commit -m "feat: схема PostgreSQL с JSONB и Docker Compose"
git commit -m "feat: подключение к Redis и кэш cache-aside"
```

6. Отправьте ветку в свой форк:

```powershell
git push -u origin lab/ivanov-pg-redis
```

7. Перед сдачей подтяните возможные изменения из репозитория преподавателя:

```powershell
git fetch upstream
git switch lab/ivanov-pg-redis
git merge upstream/main
```

При конфликтах отредактируйте файлы, выполните `git add` и завершите слияние `git commit`, затем снова `git push`.

8. Откройте запрос на слияние: на странице своего форка нажмите **Contribute → Open pull request** (или **Compare & pull request**); проверьте направление: **base** — основная ветка репозитория преподавателя (`main`), **compare/head** — ветка `lab/ivanov-pg-redis` вашего форка.

9. В описании запроса укажите: ФИО и группу, что реализовано (гибридная схема с JSONB, кэш Redis, Avalonia MVVM, CPM, Cake), как запустить проект (команды `docker compose up -d`, `dotnet run`, `dotnet cake`) и что именно проверить. Запрос не закрывайте и не сливайте самостоятельно — это делает преподаватель.

10. При получении замечаний внесите исправления в ту же ветку, закоммитьте и отправьте `git push`. Изменения автоматически отобразятся в запросе на слияние; после одобрения преподаватель выполняет слияние.

> Если хостинг позволяет, после слияния можно обновить свой форк кнопкой **Sync fork** либо командами `git fetch upstream`, `git switch main`, `git merge upstream/main`, `git push`.

---

## Шаги выполнения

### Шаг 1. Инфраструктура: Docker Compose для PostgreSQL и Redis

**Теория.** Сервисы описываются в одном файле `docker-compose.yml`. Для PostgreSQL задаём имя БД, пользователя и пароль через переменные окружения образа. Том `pgdata` сохраняет данные между перезапусками. Скрипт `init.sql`, смонтированный в `/docker-entrypoint-initdb.d/`, выполнится один раз при создании пустой базы: создаст таблицу, индексы и начальные строки. `healthcheck` позволяет понять, когда сервис реально готов принимать подключения.

**Действия.**

1. В корне клонированного репозитория создайте файл `docker-compose.yml`:

```yaml
services:
  postgres:
    image: postgres:16
    container_name: lab-postgres
    environment:
      POSTGRES_DB: labdb
      POSTGRES_USER: labuser
      POSTGRES_PASSWORD: labpassword
    ports:
      - "5432:5432"
    volumes:
      - pgdata:/var/lib/postgresql/data
      - ./init.sql:/docker-entrypoint-initdb.d/init.sql:ro
    healthcheck:
      test: ["CMD-SHELL", "pg_isready -U labuser -d labdb"]
      interval: 5s
      timeout: 5s
      retries: 10

  redis:
    image: redis:7
    container_name: lab-redis
    ports:
      - "6379:6379"
    volumes:
      - redisdata:/data
    healthcheck:
      test: ["CMD", "redis-cli", "ping"]
      interval: 5s
      timeout: 5s
      retries: 10

volumes:
  pgdata:
  redisdata:
```

2. Рядом создайте `init.sql` со схемой и начальными данными:

```sql
CREATE TABLE products (
    id         BIGSERIAL PRIMARY KEY,
    name       TEXT NOT NULL,
    category   TEXT NOT NULL,
    price      NUMERIC(12,2) NOT NULL CHECK (price >= 0),
    attributes JSONB NOT NULL DEFAULT '{}'::jsonb,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    CONSTRAINT attributes_is_object CHECK (jsonb_typeof(attributes) = 'object')
);

CREATE INDEX idx_products_attributes ON products USING GIN (attributes);
CREATE INDEX idx_products_category ON products (category);

INSERT INTO products (name, category, price, attributes) VALUES
('Ноутбук ProBook 15', 'Электроника', 89990.00,
 '{"cpu": "Intel Core i5", "ram_gb": 16, "screen": "15.6", "weight_kg": 1.7, "ports": ["USB-C", "HDMI", "USB-A"]}'),
('Кроссовки RunFast', 'Одежда', 6490.00,
 '{"size": 42, "color": "чёрный", "material": "текстиль", "waterproof": false}'),
('Кофемашина Barista', 'Бытовая техника', 24990.00,
 '{"power_w": 1450, "pressure_bar": 15, "capsule_system": "NESPRESSO", "tank_ml": 1200}');
```

3. Запустите инфраструктуру из корня репозитория:

```powershell
docker compose up -d
docker compose ps
```

4. Убедитесь, что данные и JSONB-запросы работают:

```powershell
docker compose exec postgres psql -U labuser -d labdb -c "SELECT name, attributes ->> 'cpu' AS cpu FROM products WHERE attributes ? 'cpu';"
```

> Если нужно пересоздать базу с нуля (повторно выполнить `init.sql`), остановите сервисы с удалением томов: `docker compose down -v`, затем снова `docker compose up -d`.

---

### Шаг 2. Создание проекта Avalonia и подключение пакетов

**Теория.** Проект Avalonia — обычный .NET-проект с пакетами `Avalonia`, `Avalonia.Desktop`, `Avalonia.Themes.Fluent`, `Avalonia.Fonts.Inter`. Разметка хранится в `.axaml`-файлах и компилируется в ресурсы. Библиотека `CommunityToolkit.Mvvm` даёт генерацию свойств (`[ObservableProperty]`) и команд (`[RelayCommand]`) без ручного шаблонного кода. Для БД и кэша добавляем `Npgsql` и `StackExchange.Redis`.

**Действия.**

1. В корне репозитория создайте проект:

```powershell
dotnet new install Avalonia.Templates
dotnet new avalonia.mvvm -n ProductCatalog -o ProductCatalog
```

2. Откройте `ProductCatalog/ProductCatalog.csproj` и убедитесь, что подключены нужные пакеты (версии Avalonia — актуальные 11.x):

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <TargetFramework>net8.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <AvaloniaUseCompiledBindingsByDefault>true</AvaloniaUseCompiledBindingsByDefault>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Avalonia" Version="11.3.*" />
    <PackageReference Include="Avalonia.Desktop" Version="11.3.*" />
    <PackageReference Include="Avalonia.Themes.Fluent" Version="11.3.*" />
    <PackageReference Include="Avalonia.Fonts.Inter" Version="11.3.*" />
    <PackageReference Include="Avalonia.Diagnostics" Version="11.3.*" Condition="'$(Configuration)' == 'Debug'" />
    <PackageReference Include="CommunityToolkit.Mvvm" Version="8.3.*" />
    <PackageReference Include="Npgsql" Version="8.*" />
    <PackageReference Include="StackExchange.Redis" Version="2.*" />
  </ItemGroup>
</Project>
```

3. Создайте структуру каталогов в проекте: `Models`, `Services`, `ViewModels`, `Views`. Шаблон создал лишние демонстрационные файлы — их содержимое заменим на своё.

---

### Шаг 3. Модель данных с JSON-атрибутами

**Теория.** В C# для работы с произвольным JSON удобно использовать DOM-модель `System.Text.Json.Nodes`: `JsonNode`, `JsonObject`, `JsonArray`. `JsonObject` — это изменяемый словарь ключ → `JsonNode`, его можно парсить из строки `JsonNode.Parse(json)`, править и сериализовать обратно `ToJsonString()`. В модель `Product` свойство `Attributes` (`JsonObject`) соответствует столбцу `attributes`, а вычисляемое свойство `AttributesJson` (с `[JsonIgnore]`) удобно для отображения в UI и не попадает в сериализацию кэша.

**Действия.**

1. Создайте `ProductCatalog/Models/Product.cs`:

```csharp
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ProductCatalog.Models;

public sealed class Product
{
    public long Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public JsonObject Attributes { get; set; } = new();
    public DateTimeOffset CreatedAt { get; set; }

    [JsonIgnore]
    public string AttributesJson => Attributes.ToJsonString();
}
```

---

### Шаг 4. Подключение к PostgreSQL через Npgsql

**Теория.** `NpgsqlDataSource` создаётся один раз и управляет пулом соединений. Соединение открывается на операцию и освобождается через `await using`. Значения передаются параметрами. Для `jsonb` используется `NpgsqlDbType.Jsonb`, при чтении `jsonb`-столбца можно получить строку через `GetString` и разобрать её `JsonNode.Parse`. Столбец `timestamptz` читается как `DateTimeOffset`.

**Действия.**

1. В `App.axaml.cs` (окончательно оформим в шаге 8) подготовьте строку подключения:

```
Host=localhost;Port=5432;Database=labdb;Username=labuser;Password=labpassword
```

2. Создайте `ProductCatalog/Services/ProductRepository.cs` с методами доступа к данным:

```csharp
using Npgsql;
using NpgsqlTypes;
using ProductCatalog.Models;
using System.Text.Json.Nodes;

namespace ProductCatalog.Services;

public sealed class ProductRepository
{
    private const string SelectColumns =
        "SELECT id, name, category, price, attributes, created_at FROM products";

    private readonly NpgsqlDataSource _dataSource;

    public ProductRepository(NpgsqlDataSource dataSource) => _dataSource = dataSource;

    public async Task<IReadOnlyList<Product>> GetByCategoryAsync(string? category, CancellationToken ct = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = category is null
            ? $"{SelectColumns} ORDER BY id"
            : $"{SelectColumns} WHERE category = @category ORDER BY id";
        if (category is not null)
            command.Parameters.AddWithValue("category", category);
        return await ReadProductsAsync(command, ct);
    }

    public async Task<IReadOnlyList<Product>> FindByAttributeAsync(string key, string value, CancellationToken ct = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"{SelectColumns} WHERE attributes ->> @key = @value ORDER BY id";
        command.Parameters.AddWithValue("key", key);
        command.Parameters.AddWithValue("value", value);
        return await ReadProductsAsync(command, ct);
    }

    public async Task<IReadOnlyList<Product>> FindByFilterAsync(JsonObject filter, CancellationToken ct = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"{SelectColumns} WHERE attributes @> @filter::jsonb ORDER BY id";
        command.Parameters.AddWithValue("filter", NpgsqlDbType.Jsonb, filter.ToJsonString());
        return await ReadProductsAsync(command, ct);
    }

    public async Task<long> InsertAsync(string name, string category, decimal price, JsonObject attributes, CancellationToken ct = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO products (name, category, price, attributes)
            VALUES (@name, @category, @price, @attributes)
            RETURNING id
            """;
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("category", category);
        command.Parameters.AddWithValue("price", price);
        command.Parameters.AddWithValue("attributes", NpgsqlDbType.Jsonb, attributes.ToJsonString());
        var id = await command.ExecuteScalarAsync(ct);
        return Convert.ToInt64(id);
    }

    public async Task UpdateAttributesAsync(long id, JsonObject attributes, CancellationToken ct = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE products SET attributes = @attributes WHERE id = @id";
        command.Parameters.AddWithValue("attributes", NpgsqlDbType.Jsonb, attributes.ToJsonString());
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM products WHERE id = @id";
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<string>> GetCategoriesAsync(CancellationToken ct = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(ct);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT DISTINCT category FROM products ORDER BY category";
        var result = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            result.Add(reader.GetString(0));
        return result;
    }

    private static async Task<IReadOnlyList<Product>> ReadProductsAsync(NpgsqlCommand command, CancellationToken ct)
    {
        var result = new List<Product>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            result.Add(new Product
            {
                Id = reader.GetInt64(0),
                Name = reader.GetString(1),
                Category = reader.GetString(2),
                Price = reader.GetDecimal(3),
                Attributes = JsonNode.Parse(reader.GetString(4)) as JsonObject ?? new JsonObject(),
                CreatedAt = reader.GetFieldValue<DateTimeOffset>(5)
            });
        }
        return result;
    }
}
```

---

### Шаг 5. Подключение к Redis и сервис кэша

**Теория.** `ConnectionMultiplexer.Connect("localhost:6379,abortConnect=false")` создаёт разделяемого клиента; `abortConnect=false` позволяет приложению стартовать даже при недоступном Redis. `IDatabase` даёт `StringGetAsync`/`StringSetAsync`. Значения сериализуются в JSON через `System.Text.Json`. Для инвалидации используем счётчик версии: ключ `lab:products:version` увеличивается командой `StringIncrementAsync` при любой записи; ключи данных включают версию, поэтому старые записи перестают читаться и истекают по TTL.

**Действия.**

1. Создайте `ProductCatalog/Services/RedisCacheService.cs`:

```csharp
using StackExchange.Redis;
using System.Text.Json;

namespace ProductCatalog.Services;

public sealed class RedisCacheService : IDisposable
{
    private const string VersionKey = "lab:products:version";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly ConnectionMultiplexer _connection;
    private readonly IDatabase _database;

    public RedisCacheService(string connectionString)
    {
        _connection = ConnectionMultiplexer.Connect(connectionString);
        _database = _connection.GetDatabase();
    }

    public async Task<T?> GetAsync<T>(string key)
    {
        var value = await _database.StringGetAsync(key);
        if (value.IsNullOrEmpty)
            return default;
        return JsonSerializer.Deserialize<T>(value.ToString(), JsonOptions);
    }

    public Task SetAsync<T>(string key, T value, TimeSpan? expiry = null)
    {
        var json = JsonSerializer.Serialize(value, JsonOptions);
        return _database.StringSetAsync(key, json, expiry);
    }

    public async Task<long> GetVersionAsync()
    {
        var value = await _database.StringGetAsync(VersionKey);
        return value.IsNullOrEmpty ? 0 : (long)value;
    }

    public Task<long> BumpVersionAsync() => _database.StringIncrementAsync(VersionKey);

    public void Dispose() => _connection.Dispose();
}
```

2. Создайте `ProductCatalog/Services/ProductService.cs`, объединяющий репозиторий и кэш по схеме cache-aside:

```csharp
using ProductCatalog.Models;
using System.Text.Json.Nodes;

namespace ProductCatalog.Services;

public sealed class ProductService
{
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(2);

    private readonly ProductRepository _repository;
    private readonly RedisCacheService _cache;

    public ProductService(ProductRepository repository, RedisCacheService cache)
    {
        _repository = repository;
        _cache = cache;
    }

    public async Task<(IReadOnlyList<Product> Items, bool FromCache)> GetProductsAsync(string? category, CancellationToken ct = default)
    {
        var version = await _cache.GetVersionAsync();
        var key = $"lab:products:v{version}:category:{category ?? "all"}";

        var cached = await _cache.GetAsync<List<Product>>(key);
        if (cached is not null)
            return (cached, true);

        var items = await _repository.GetByCategoryAsync(category, ct);
        await _cache.SetAsync(key, items.ToList(), CacheTtl);
        return (items, false);
    }

    public Task<IReadOnlyList<string>> GetCategoriesAsync(CancellationToken ct = default)
        => _repository.GetCategoriesAsync(ct);

    public Task<IReadOnlyList<Product>> FindByAttributeAsync(string key, string value, CancellationToken ct = default)
        => _repository.FindByAttributeAsync(key, value, ct);

    public async Task AddAsync(string name, string category, decimal price, JsonObject attributes, CancellationToken ct = default)
    {
        await _repository.InsertAsync(name, category, price, attributes, ct);
        await _cache.BumpVersionAsync();
    }

    public async Task UpdateAttributesAsync(long id, JsonObject attributes, CancellationToken ct = default)
    {
        await _repository.UpdateAttributesAsync(id, attributes, ct);
        await _cache.BumpVersionAsync();
    }

    public async Task DeleteAsync(long id, CancellationToken ct = default)
    {
        await _repository.DeleteAsync(id, ct);
        await _cache.BumpVersionAsync();
    }
}
```

---

### Шаг 6. ViewModel по шаблону MVVM

**Теория.** ViewModel хранит состояние экрана (выбранная категория, список товаров, поля формы, статус) и команды. `[ObservableProperty]` на приватном поле `_selectedCategory` генерирует публичное свойство `SelectedCategory` с уведомлением UI; частичный метод `OnSelectedCategoryChanged` вызывается при его изменении. `[RelayCommand]` на методе `LoadProductsAsync` создаёт команду `LoadProductsCommand`, привязываемую к кнопке. Все обращения к БД — асинхронные, ошибки перехватываются и выводятся в свойство `Status`, чтобы не ронять приложение. Флаг `_suppressCategoryReload` нужен, чтобы перезаполнение списка категорий не вызывало лишних загрузок.

**Действия.**

1. Создайте `ProductCatalog/ViewModels/MainWindowViewModel.cs`:

```csharp
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProductCatalog.Models;
using ProductCatalog.Services;
using System.Collections.ObjectModel;
using System.Text.Json.Nodes;

namespace ProductCatalog.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    public const string AllCategories = "Все категории";

    private readonly ProductService _service;
    private bool _suppressCategoryReload;

    public ObservableCollection<Product> Products { get; } = new();
    public ObservableCollection<string> Categories { get; } = new() { AllCategories };

    [ObservableProperty] private string? _selectedCategory = AllCategories;
    [ObservableProperty] private Product? _selectedProduct;
    [ObservableProperty] private string _status = "Загрузка...";

    [ObservableProperty] private string _newName = string.Empty;
    [ObservableProperty] private string _newCategory = string.Empty;
    [ObservableProperty] private decimal _newPrice;
    [ObservableProperty] private string _newAttributesJson = "{}";

    [ObservableProperty] private string _searchKey = string.Empty;
    [ObservableProperty] private string _searchValue = string.Empty;

    public MainWindowViewModel(ProductService service) => _service = service;

    public async Task InitializeAsync()
    {
        await ReloadCategoriesAsync();
        await LoadProductsAsync();
    }

    partial void OnSelectedCategoryChanged(string? value)
    {
        if (!_suppressCategoryReload)
            _ = LoadProductsAsync();
    }

    [RelayCommand]
    private async Task LoadProductsAsync()
    {
        await GuardAsync(async () =>
        {
            var category = SelectedCategory == AllCategories ? null : SelectedCategory;
            var (items, fromCache) = await _service.GetProductsAsync(category);
            ReplaceProducts(items);
            Status = fromCache
                ? $"Загружено из кэша Redis: {items.Count} товар(ов)"
                : $"Загружено из PostgreSQL: {items.Count} товар(ов)";
        });
    }

    [RelayCommand]
    private async Task SearchByAttributeAsync()
    {
        if (string.IsNullOrWhiteSpace(SearchKey))
        {
            Status = "Укажите ключ атрибута для поиска";
            return;
        }

        await GuardAsync(async () =>
        {
            var items = await _service.FindByAttributeAsync(SearchKey.Trim(), SearchValue.Trim());
            ReplaceProducts(items);
            Status = $"Найдено по атрибуту «{SearchKey}» = «{SearchValue}»: {items.Count}";
        });
    }

    [RelayCommand]
    private async Task AddProductAsync()
    {
        if (string.IsNullOrWhiteSpace(NewName) || string.IsNullOrWhiteSpace(NewCategory))
        {
            Status = "Укажите название и категорию товара";
            return;
        }

        JsonObject attributes;
        try
        {
            var raw = string.IsNullOrWhiteSpace(NewAttributesJson) ? "{}" : NewAttributesJson;
            attributes = JsonNode.Parse(raw) as JsonObject
                         ?? throw new FormatException("ожидался JSON-объект");
        }
        catch (Exception ex)
        {
            Status = $"Некорректные атрибуты JSON: {ex.Message}";
            return;
        }

        await GuardAsync(async () =>
        {
            await _service.AddAsync(NewName.Trim(), NewCategory.Trim(), NewPrice, attributes);
            NewName = string.Empty;
            NewCategory = string.Empty;
            NewPrice = 0;
            NewAttributesJson = "{}";
            await ReloadCategoriesAsync();
            await LoadProductsAsync();
            Status = "Товар добавлен. " + Status;
        });
    }

    [RelayCommand]
    private async Task DeleteSelectedProductAsync()
    {
        if (SelectedProduct is null)
        {
            Status = "Выберите товар в списке";
            return;
        }

        await GuardAsync(async () =>
        {
            await _service.DeleteAsync(SelectedProduct.Id);
            SelectedProduct = null;
            await ReloadCategoriesAsync();
            await LoadProductsAsync();
            Status = "Товар удалён. " + Status;
        });
    }

    private async Task ReloadCategoriesAsync()
    {
        var categories = await _service.GetCategoriesAsync();
        _suppressCategoryReload = true;
        try
        {
            var current = SelectedCategory;
            Categories.Clear();
            Categories.Add(AllCategories);
            foreach (var category in categories)
                Categories.Add(category);
            SelectedCategory = Categories.Contains(current ?? string.Empty) ? current : AllCategories;
        }
        finally
        {
            _suppressCategoryReload = false;
        }
    }

    private void ReplaceProducts(IEnumerable<Product> items)
    {
        Products.Clear();
        foreach (var product in items)
            Products.Add(product);
    }

    private async Task GuardAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            Status = $"Ошибка: {ex.Message}";
        }
    }
}
```

---

### Шаг 7. Представление Avalonia (XAML) и связывание

**Теория.** В XAML окно описывает расположение элементов (`Grid`, `StackPanel`, `ListBox`, `TextBox`, `ComboBox`, `Button`) и привязки к свойствам ViewModel. Атрибут `x:DataType` включает компилируемые привязки: компилятор проверяет, что у ViewModel есть указанные свойства и команды. Для списка задаётся `ItemTemplate` с `DataTemplate`, где `x:DataType` указывает тип элемента. `StringFormat` форматирует цену. Поля ввода привязаны двусторонне к свойствам формы, кнопки — к командам.

**Действия.**

1. Замените `ProductCatalog/Views/MainWindow.axaml`:

```xml
<Window xmlns="https://github.com/avaloniaui"
        xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
        xmlns:vm="using:ProductCatalog.ViewModels"
        xmlns:models="using:ProductCatalog.Models"
        x:Class="ProductCatalog.Views.MainWindow"
        x:DataType="vm:MainWindowViewModel"
        Title="Каталог товаров: PostgreSQL + JSONB + Redis"
        Width="1100" Height="720">

  <Grid Margin="12" RowDefinitions="Auto,Auto,Auto,*,Auto" RowSpacing="10">

    <StackPanel Grid.Row="0" Orientation="Horizontal" Spacing="8">
      <TextBlock Text="Категория:" VerticalAlignment="Center"/>
      <ComboBox ItemsSource="{Binding Categories}"
                SelectedItem="{Binding SelectedCategory}"
                Width="240"/>
      <Button Content="Обновить" Command="{Binding LoadProductsCommand}"/>
    </StackPanel>

    <StackPanel Grid.Row="1" Orientation="Horizontal" Spacing="8">
      <TextBox Watermark="Название" Text="{Binding NewName}" Width="200"/>
      <TextBox Watermark="Категория" Text="{Binding NewCategory}" Width="160"/>
      <TextBox Watermark="Цена" Text="{Binding NewPrice}" Width="100"/>
      <TextBox Watermark='JSON-атрибуты, например "cpu": "i5"' Text="{Binding NewAttributesJson}" Width="340"/>
      <Button Content="Добавить" Command="{Binding AddProductCommand}"/>
    </StackPanel>

    <StackPanel Grid.Row="2" Orientation="Horizontal" Spacing="8">
      <TextBlock Text="Поиск по атрибуту:" VerticalAlignment="Center"/>
      <TextBox Watermark="Ключ (например, ram_gb)" Text="{Binding SearchKey}" Width="200"/>
      <TextBox Watermark="Значение (например, 16)" Text="{Binding SearchValue}" Width="200"/>
      <Button Content="Найти" Command="{Binding SearchByAttributeCommand}"/>
      <Button Content="Показать все" Command="{Binding LoadProductsCommand}"/>
    </StackPanel>

    <ListBox Grid.Row="3"
             ItemsSource="{Binding Products}"
             SelectedItem="{Binding SelectedProduct}">
      <ListBox.ItemTemplate>
        <DataTemplate x:DataType="models:Product">
          <StackPanel Margin="4" Spacing="2">
            <TextBlock FontWeight="Bold" Text="{Binding Name}"/>
            <TextBlock Text="{Binding Category}"/>
            <TextBlock Text="{Binding Price, StringFormat='Цена: {0:N2}'}"/>
            <TextBlock TextWrapping="Wrap" Foreground="Gray" Text="{Binding AttributesJson}"/>
          </StackPanel>
        </DataTemplate>
      </ListBox.ItemTemplate>
    </ListBox>

    <Grid Grid.Row="4" ColumnDefinitions="*,Auto">
      <TextBlock Grid.Column="0" VerticalAlignment="Center" TextWrapping="Wrap" Text="{Binding Status}"/>
      <Button Grid.Column="1" Content="Удалить выбранный" Command="{Binding DeleteSelectedProductCommand}"/>
    </Grid>

  </Grid>
</Window>
```

2. В `ProductCatalog/Views/MainWindow.axaml.cs` вызовите инициализацию ViewModel после открытия окна:

```csharp
using Avalonia.Controls;
using ProductCatalog.ViewModels;

namespace ProductCatalog.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        if (DataContext is MainWindowViewModel vm)
            await vm.InitializeAsync();
    }
}
```

---

### Шаг 8. Сборка приложения: App и Program

**Теория.** Точка входа `Program` настраивает `AppBuilder` и запускает классический desktop-lifetime. В `App.OnFrameworkInitializationCompleted` создаются долгоживущие сервисы (источник данных PostgreSQL, клиент Redis, сервисный слой) и окно с ViewModel в `DataContext`. Ресурсы освобождаются при завершении приложения через `Dispose`. Такой ручной «composition root» нагляден для небольшого приложения; в больших проектах используют DI-контейнер.

**Действия.**

1. `ProductCatalog/App.axaml` приведите к виду:

```xml
<Application xmlns="https://github.com/avaloniaui"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             x:Class="ProductCatalog.App"
             RequestedThemeVariant="Default">
  <Application.Styles>
    <FluentTheme />
  </Application.Styles>
</Application>
```

2. `ProductCatalog/App.axaml.cs`:

```csharp
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Npgsql;
using ProductCatalog.Services;
using ProductCatalog.ViewModels;
using ProductCatalog.Views;

namespace ProductCatalog;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            const string pgConnection =
                "Host=localhost;Port=5432;Database=labdb;Username=labuser;Password=labpassword";
            const string redisConnection = "localhost:6379,abortConnect=false";

            var dataSource = new NpgsqlDataSourceBuilder(pgConnection).Build();
            var cache = new RedisCacheService(redisConnection);
            var repository = new ProductRepository(dataSource);
            var service = new ProductService(repository, cache);

            desktop.MainWindow = new MainWindow
            {
                DataContext = new MainWindowViewModel(service)
            };

            desktop.ShutdownRequested += (_, _) =>
            {
                cache.Dispose();
                dataSource.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}
```

3. `ProductCatalog/Program.cs` (стандартный для Avalonia):

```csharp
using Avalonia;

namespace ProductCatalog;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args) => BuildAvaloniaApp()
        .StartWithClassicDesktopLifetime(args);

    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
```

4. Соберите проект из корня репозитория:

```powershell
dotnet build ProductCatalog/ProductCatalog.csproj
```

---

### Шаг 9. Запуск и проверка сценариев работы с JSONB и кэшем

**Теория.** При первом открытии список читается из PostgreSQL (промах кэша) и сохраняется в Redis с TTL. Повторное открытие той же категории при неизменных данных должно вернуть результат из кэша — приложение сообщает об этом в строке статуса. После добавления или удаления товара версия кэша увеличивается, поэтому следующий запрос снова идёт в БД. Поиск по атрибуту использует оператор `->>` и выполняется напрямую в БД (можно кэшировать аналогично как дополнительное упражнение). Проверить содержимое кэша можно командой `redis-cli`.

**Действия.**

1. Убедитесь, что контейнеры запущены: `docker compose ps`.
2. Запустите приложение из корня репозитория:

```powershell
dotnet run --project ProductCatalog/ProductCatalog.csproj
```

3. Выполните сценарий:
   - выберите категорию «Электроника» — в статусе появится «Загружено из PostgreSQL»;
   - переключитесь на «Все категории» и обратно на «Электроника» — для повторного запроса появится «Загружено из кэша Redis»;
   - посмотрите ключи в Redis:

```powershell
docker compose exec redis redis-cli KEYS "lab:*"
docker compose exec redis redis-cli GET "lab:products:version"
```

4. Добавьте товар, например: название «Смартфон X», категория «Электроника», цена `45990`, атрибуты `{"screen": "6.5", "ram_gb": 8, "battery_mah": 5000, "nfc": true}`. После добавления статус покажет загрузку из PostgreSQL — значит, версия кэша изменилась и старые ключи больше не используются.
5. Найдите товары по атрибуту: ключ `ram_gb`, значение `8` — в списке останется добавленный смартфон (и другие товары с таким атрибутом, если есть). Попробуйте ключ `waterproof` со значением `false` — найдётся кроссовок.
6. Удалите товар: выберите его в списке и нажмите «Удалить выбранный».
7. Дополнительно проверьте гибридность запросом в psql:

```powershell
docker compose exec postgres psql -U labuser -d labdb -c "SELECT category, count(*), array_agg(DISTINCT jsonb_object_keys(attributes)) AS keys FROM products GROUP BY category;"
```

---

## Расширение: управление зависимостями и автоматизация сборки

### CPM (Central Package Management)

**Теория.** По умолчанию версия каждого NuGet-пакета указывается прямо в `.csproj`, и при нескольких проектах в решении версии одного и того же пакета легко расходятся. **Central Package Management (CPM)** — механизм NuGet, при котором версии всех пакетов задаются в одном файле `Directory.Packages.props` в корне решения, а в проектах остаётся только имя пакета без атрибута `Version`. NuGet автоматически подхватывает этот файл для всех проектов ниже по дереву каталогов. Дополнительно можно включить «закрепление» транзитивных зависимостей (`CentralPackageTransitivePinningEnabled`), чтобы версии, пришедшие косвенно, тоже фиксировались централизованно.

**Действия.**

1. В корне репозитория (рядом с `docker-compose.yml`, над папкой `ProductCatalog`) создайте `Directory.Packages.props`:

```xml
<Project>
  <PropertyGroup>
    <ManagePackageVersionsCentrally>true</ManagePackageVersionsCentrally>
  </PropertyGroup>
  <ItemGroup>
    <PackageVersion Include="Avalonia" Version="11.3.*" />
    <PackageVersion Include="Avalonia.Desktop" Version="11.3.*" />
    <PackageVersion Include="Avalonia.Themes.Fluent" Version="11.3.*" />
    <PackageVersion Include="Avalonia.Fonts.Inter" Version="11.3.*" />
    <PackageVersion Include="Avalonia.Diagnostics" Version="11.3.*" />
    <PackageVersion Include="CommunityToolkit.Mvvm" Version="8.3.*" />
    <PackageVersion Include="Npgsql" Version="8.*" />
    <PackageVersion Include="StackExchange.Redis" Version="2.*" />
  </ItemGroup>
</Project>
```

2. В `ProductCatalog/ProductCatalog.csproj` уберите атрибуты `Version` у всех `PackageReference`:

```xml
<ItemGroup>
  <PackageReference Include="Avalonia" />
  <PackageReference Include="Avalonia.Desktop" />
  <PackageReference Include="Avalonia.Themes.Fluent" />
  <PackageReference Include="Avalonia.Fonts.Inter" />
  <PackageReference Include="Avalonia.Diagnostics" Condition="'$(Configuration)' == 'Debug'" />
  <PackageReference Include="CommunityToolkit.Mvvm" />
  <PackageReference Include="Npgsql" />
  <PackageReference Include="StackExchange.Redis" />
</ItemGroup>
```

3. Выполните `dotnet restore` и убедитесь, что сборка использует централизованные версии.

> Примечание: `Directory.Packages.props` должен находиться в каталоге-предке папки проекта. Если проект лежит отдельно от репозитория, положите файл рядом с `.csproj`.

---

### Cake (Cake Build)

**Теория.** Cake — кроссплатформенная система автоматизации сборки для .NET: сценарий пишется на C# (`build.cake`), описывает задачи (`Task`) и их зависимости (`IsDependentOn`), а запускается через `dotnet cake`. Cake удобен, когда нужно объединить в один конвейер восстановление пакетов, сборку, запуск инфраструктуры (`docker compose`), тесты и публикацию, не завязываясь на конкретную ОС или CI-систему. Инструмент ставится как локальный .NET-инструмент (`.config/dotnet-tools.json`) и вызывается командой `dotnet cake`.

**Действия.**

1. Подключите Cake как локальный инструмент в корне репозитория:

```powershell
dotnet new tool-manifest
dotnet tool install Cake.Tool
```

2. Создайте в корне репозитория `build.cake`:

```csharp
var target = Argument("target", "Build");
var configuration = Argument("configuration", "Release");

Task("Clean")
    .Does(() => CleanDirectory("./ProductCatalog/bin"));

Task("Infra")
    .Description("Поднять PostgreSQL и Redis через Docker Compose")
    .Does(() =>
    {
        var exitCode = StartProcess("docker", new ProcessSettings
        {
            Arguments = "compose up -d"
        });
        if (exitCode != 0)
            throw new CakeException("docker compose up завершился с ошибкой");
    });

Task("Restore")
    .IsDependentOn("Clean")
    .Does(() => DotNetRestore("./ProductCatalog/ProductCatalog.csproj"));

Task("Build")
    .IsDependentOn("Restore")
    .Does(() => DotNetBuild("./ProductCatalog/ProductCatalog.csproj", new DotNetBuildSettings
    {
        Configuration = configuration,
        NoRestore = true
    }));

Task("Run")
    .Description("Запуск приложения при поднятой инфраструктуре")
    .IsDependentOn("Infra")
    .IsDependentOn("Build")
    .Does(() => StartProcess("dotnet", new ProcessSettings
    {
        Arguments = $"run --project ./ProductCatalog/ProductCatalog.csproj -c {configuration} --no-build"
    }));

Task("Default")
    .IsDependentOn("Build");

RunTarget(target);
```

3. Запустите сценарии:

```powershell
dotnet cake                 # цель по умолчанию: Build
dotnet cake --target=Infra  # только поднять контейнеры
dotnet cake --target=Run    # инфраструктура + сборка + запуск приложения
```

> Если Cake не находит `dotnet` или `docker` в `PATH`, установите инструменты в системе или укажите полные пути к исполняемым файлам.

---

## Дополнительное задание: unit-тесты с моками (xUnit + Moq)

**Теория.** **Unit-тест** проверяет одну единицу кода — обычно отдельный метод или класс — изолированно от внешнего окружения. Тесты запускаются автоматически и не должны требовать поднятых PostgreSQL и Redis: зависимости, работающие с сетью или диском, заменяются **моками** (test doubles). Фреймворк **xUnit** предоставляет атрибуты `[Fact]` (одиночный тест) и `[Theory]` с `[InlineData]` (параметризованный тест), а также класс `Assert` с проверками `Assert.Equal`, `Assert.True`, `Assert.Single` и др. Тест принято строить по схеме **AAA**: Arrange (подготовка данных и настроек моков), Act (вызов тестируемого метода), Assert (проверка результата и взаимодействий).

Библиотека **Moq** создаёт моки по интерфейсам: `new Mock<IProductRepository>()`, настройка вызова через `Setup(...).ReturnsAsync(...)`, проверка факта вызова через `Verify(..., Times.Once / Times.Never)`, сопоставление любых аргументов через `It.IsAny<T>()`. Чтобы класс `ProductService` можно было тестировать в изоляции, его зависимости описываются интерфейсами (`IProductRepository`, `IRedisCacheService`) — это проявление принципа инверсии зависимостей: сервис зависит от абстракций, а не от конкретных Npgsql/Redis-реализаций. Благодаря этому проверяется логика cache-aside: при попадании в кэш репозиторий не вызывается, при промахе данные читаются из репозитория и записываются в кэш, а операции изменения увеличивают версию кэша.

**Действия.**

1. Введите интерфейсы для зависимостей `ProductService`. Создайте `ProductCatalog/Services/IProductRepository.cs`:

```csharp
using ProductCatalog.Models;
using System.Text.Json.Nodes;

namespace ProductCatalog.Services;

public interface IProductRepository
{
    Task<IReadOnlyList<Product>> GetByCategoryAsync(string? category, CancellationToken ct = default);
    Task<IReadOnlyList<Product>> FindByAttributeAsync(string key, string value, CancellationToken ct = default);
    Task<IReadOnlyList<Product>> FindByFilterAsync(JsonObject filter, CancellationToken ct = default);
    Task<long> InsertAsync(string name, string category, decimal price, JsonObject attributes, CancellationToken ct = default);
    Task UpdateAttributesAsync(long id, JsonObject attributes, CancellationToken ct = default);
    Task DeleteAsync(long id, CancellationToken ct = default);
    Task<IReadOnlyList<string>> GetCategoriesAsync(CancellationToken ct = default);
}
```

и `ProductCatalog/Services/IRedisCacheService.cs`:

```csharp
namespace ProductCatalog.Services;

public interface IRedisCacheService
{
    Task<T?> GetAsync<T>(string key);
    Task SetAsync<T>(string key, T value, TimeSpan? expiry = null);
    Task<long> GetVersionAsync();
    Task<long> BumpVersionAsync();
}
```

2. Укажите реализацию интерфейсов: `ProductRepository : IProductRepository`, `RedisCacheService : IRedisCacheService, IDisposable`, а в `ProductService` замените типы полей и параметров конструктора на `IProductRepository` и `IRedisCacheService`. В `App.axaml.cs` менять ничего не нужно: конкретные классы по-прежнему передаются в конструктор `ProductService`.

3. В корне репозитория создайте тестовый проект и подключите пакеты:

```powershell
dotnet new xunit -n ProductCatalog.Tests -o ProductCatalog.Tests
dotnet add ProductCatalog.Tests/ProductCatalog.Tests.csproj reference ProductCatalog/ProductCatalog.csproj
dotnet add ProductCatalog.Tests/ProductCatalog.Tests.csproj package Moq
```

При использовании CPM (см. раздел выше) версии `Microsoft.NET.Test.Sdk`, `xunit`, `xunit.runner.visualstudio` и `Moq` добавьте в `Directory.Packages.props`, а в тестовом `.csproj` оставьте `PackageReference` без атрибута `Version`.

4. Создайте `ProductCatalog.Tests/ProductServiceTests.cs`:

```csharp
using Moq;
using ProductCatalog.Models;
using ProductCatalog.Services;
using System.Text.Json.Nodes;
using Xunit;

namespace ProductCatalog.Tests;

public class ProductServiceTests
{
    private readonly Mock<IProductRepository> _repository = new();
    private readonly Mock<IRedisCacheService> _cache = new();
    private readonly ProductService _service;

    public ProductServiceTests()
    {
        _service = new ProductService(_repository.Object, _cache.Object);
    }

    [Fact]
    public async Task GetProductsAsync_CacheHit_ReturnsCachedItemsWithoutRepositoryCall()
    {
        var category = "Электроника";
        var cached = new List<Product>
        {
            new()
            {
                Id = 1,
                Name = "Ноутбук",
                Category = category,
                Price = 89990m,
                Attributes = new JsonObject { ["ram_gb"] = 16 }
            }
        };
        _cache.Setup(c => c.GetVersionAsync()).ReturnsAsync(3);
        _cache.Setup(c => c.GetAsync<List<Product>>("lab:products:v3:category:Электроника"))
              .ReturnsAsync(cached);

        var (items, fromCache) = await _service.GetProductsAsync(category);

        Assert.True(fromCache);
        Assert.Single(items);
        Assert.Equal("Ноутбук", items[0].Name);
        _repository.Verify(
            r => r.GetByCategoryAsync(It.IsAny<string?>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    [Fact]
    public async Task GetProductsAsync_CacheMiss_LoadsFromRepositoryAndStoresInCache()
    {
        var category = "Одежда";
        var dbItems = new List<Product>
        {
            new() { Id = 2, Name = "Кроссовки", Category = category, Price = 6490m }
        };
        _cache.Setup(c => c.GetVersionAsync()).ReturnsAsync(0);
        _cache.Setup(c => c.GetAsync<List<Product>>(It.IsAny<string>()))
              .ReturnsAsync((List<Product>?)null);
        _cache.Setup(c => c.SetAsync(It.IsAny<string>(), It.IsAny<List<Product>>(), It.IsAny<TimeSpan?>()))
              .Returns(Task.CompletedTask);
        _repository.Setup(r => r.GetByCategoryAsync(category, It.IsAny<CancellationToken>()))
                   .ReturnsAsync(dbItems);

        var (items, fromCache) = await _service.GetProductsAsync(category);

        Assert.False(fromCache);
        Assert.Single(items);
        Assert.Equal("Кроссовки", items[0].Name);
        _cache.Verify(
            c => c.SetAsync("lab:products:v0:category:Одежда", It.IsAny<List<Product>>(), It.IsAny<TimeSpan?>()),
            Times.Once);
    }

    [Fact]
    public async Task AddAsync_InsertsProductAndInvalidatesCacheVersion()
    {
        var attributes = new JsonObject { ["color"] = "чёрный" };
        _repository.Setup(r => r.InsertAsync("Футболка", "Одежда", 1990m, attributes, It.IsAny<CancellationToken>()))
                   .ReturnsAsync(10);

        await _service.AddAsync("Футболка", "Одежда", 1990m, attributes);

        _repository.Verify(
            r => r.InsertAsync("Футболка", "Одежда", 1990m, attributes, It.IsAny<CancellationToken>()),
            Times.Once);
        _cache.Verify(c => c.BumpVersionAsync(), Times.Once);
    }

    [Fact]
    public async Task DeleteAsync_DeletesProductAndInvalidatesCacheVersion()
    {
        await _service.DeleteAsync(42);

        _repository.Verify(r => r.DeleteAsync(42, It.IsAny<CancellationToken>()), Times.Once);
        _cache.Verify(c => c.BumpVersionAsync(), Times.Once);
    }
}
```

5. Запустите тесты (поднятые контейнеры PostgreSQL и Redis не требуются):

```powershell
dotnet test
```

---

## Дополнительное задание: интеграционные тесты (xUnit + Testcontainers)

**Теория.** **Unit-тесты** проверяют класс изолированно, с моками вместо внешних зависимостей, но не проверяют реальные SQL-запросы к PostgreSQL, операторы JSONB и работу с Redis. **Интеграционный тест** проверяет взаимодействие нескольких компонентов приложения (репозиторий и сервис) с настоящими PostgreSQL и Redis. Чтобы тесты были воспроизводимыми и не зависели от заранее поднятой инфраструктуры, используется **Testcontainers for .NET**: библиотека запускает Docker-контейнеры прямо из тестового кода на время выполнения тестов, ждёт готовности сервисов и удаляет контейнеры после завершения. Пакеты `Testcontainers.PostgreSql` и `Testcontainers.Redis` предоставляют билдеры `PostgreSqlBuilder` и `RedisBuilder`; методы `StartAsync()`/`DisposeAsync()` управляют жизненным циклом контейнеров, а `GetConnectionString()` возвращает строку подключения (для PostgreSQL — `Host=...;Port=...;...`, для Redis — `host:port`). В xUnit общий ресурс для класса тестов создаётся через **fixture**: класс с `IClassFixture<T>` получает экземпляр фикстуры в конструкторе, а фикстура реализует `IAsyncLifetime` (`InitializeAsync`/`DisposeAsync`), чтобы асинхронно запустить и остановить контейнеры. Требуется запущенный Docker (Docker Desktop или Docker Engine); при первом запуске Testcontainers скачает образы `postgres:16` и `redis:7`.

**Действия.**

1. Подключите пакеты Testcontainers в тестовый проект `ProductCatalog.Tests`:

```powershell
dotnet add ProductCatalog.Tests/ProductCatalog.Tests.csproj package Testcontainers.PostgreSql
dotnet add ProductCatalog.Tests/ProductCatalog.Tests.csproj package Testcontainers.Redis
```

При использовании CPM (см. раздел выше) добавьте `PackageVersion` для `Testcontainers.PostgreSql` и `Testcontainers.Redis` в `Directory.Packages.props`, а в `.csproj` оставьте `PackageReference` без атрибута `Version`.

2. Чтобы тесты могли выполнить `init.sql` в контейнере, добавьте файл в выходной каталог тестового проекта. В `ProductCatalog.Tests/ProductCatalog.Tests.csproj`:

```xml
<ItemGroup>
  <None Include="..\init.sql" CopyToOutputDirectory="PreserveNewest" Link="init.sql" />
</ItemGroup>
```

3. Создайте `ProductCatalog.Tests/InfrastructureFixture.cs`:

```csharp
using Npgsql;
using Testcontainers.PostgreSql;
using Testcontainers.Redis;
using Xunit;

namespace ProductCatalog.Tests;

public sealed class InfrastructureFixture : IAsyncLifetime
{
    public PostgreSqlContainer Postgres { get; } = new PostgreSqlBuilder()
        .WithImage("postgres:16")
        .WithDatabase("labdb")
        .WithUsername("labuser")
        .WithPassword("labpassword")
        .Build();

    public RedisContainer Redis { get; } = new RedisBuilder()
        .WithImage("redis:7")
        .Build();

    public string PostgresConnectionString => Postgres.GetConnectionString();
    public string RedisConnectionString => Redis.GetConnectionString();

    public async Task InitializeAsync()
    {
        await Postgres.StartAsync();
        await Redis.StartAsync();

        var initSql = await File.ReadAllTextAsync(
            Path.Combine(AppContext.BaseDirectory, "init.sql"));

        await using var connection = new NpgsqlConnection(PostgresConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(initSql, connection);
        await command.ExecuteNonQueryAsync();
    }

    public async Task DisposeAsync()
    {
        await Redis.DisposeAsync();
        await Postgres.DisposeAsync();
    }
}
```

> В xUnit v3 методы интерфейса `IAsyncLifetime` возвращают `ValueTask` — в этом случае замените `Task` на `ValueTask` в сигнатурах `InitializeAsync` и `DisposeAsync`.

4. Создайте `ProductCatalog.Tests/ProductIntegrationTests.cs`:

```csharp
using Npgsql;
using ProductCatalog.Services;
using System.Text.Json.Nodes;
using Xunit;

namespace ProductCatalog.Tests;

public sealed class ProductIntegrationTests : IClassFixture<InfrastructureFixture>, IDisposable
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly RedisCacheService _cache;
    private readonly ProductService _service;

    public ProductIntegrationTests(InfrastructureFixture infra)
    {
        _dataSource = new NpgsqlDataSourceBuilder(infra.PostgresConnectionString).Build();
        _cache = new RedisCacheService(infra.RedisConnectionString);
        _service = new ProductService(new ProductRepository(_dataSource), _cache);
    }

    [Fact]
    public async Task GetProductsAsync_FirstCallLoadsFromDatabase_SecondCallComesFromCache()
    {
        var (first, firstFromCache) = await _service.GetProductsAsync("Электроника");
        var (second, secondFromCache) = await _service.GetProductsAsync("Электроника");

        Assert.False(firstFromCache);
        Assert.True(secondFromCache);
        Assert.Equal(first.Count, second.Count);
        Assert.Contains(first, p => p.Name == "Ноутбук ProBook 15");
    }

    [Fact]
    public async Task AddProduct_WithDynamicJsonAttributes_IsFoundByAttributeAndInvalidatesCache()
    {
        var attributes = new JsonObject
        {
            ["screen"] = "6.5",
            ["ram_gb"] = 8,
            ["nfc"] = true
        };

        await _service.AddAsync("Смартфон X", "Электроника", 45990m, attributes);

        var found = await _service.FindByAttributeAsync("ram_gb", "8");
        var smartphone = Assert.Single(found, p => p.Name == "Смартфон X");
        Assert.Equal(45990m, smartphone.Price);
        Assert.True(smartphone.Attributes["nfc"]!.GetValue<bool>());

        var (items, fromCache) = await _service.GetProductsAsync("Электроника");
        Assert.False(fromCache);
        Assert.Contains(items, p => p.Name == "Смартфон X");
    }

    public void Dispose()
    {
        _cache.Dispose();
        _dataSource.Dispose();
    }
}
```

5. Запустите тесты (нужен запущенный Docker; контейнеры PostgreSQL и Redis из `docker-compose.yml` не используются — Testcontainers поднимает собственные):

```powershell
dotnet test
```

---

## Вопросы для самоконтроля

1. Чем `jsonb` отличается от `json` и почему для индексируемых атрибутов выбирают `jsonb`?
2. Что делает оператор `@>` и какой индекс его ускоряет?
3. Опишите схему cache-aside и роль TTL.
4. Почему инвалидация через версию ключа надёжнее, чем удаление ключей по шаблону?
5. Зачем `ConnectionMultiplexer` создаётся один раз на приложение?
6. Какие задачи решают `ObservableObject`, `ObservableCollection` и `[RelayCommand]` в MVVM?
7. Когда атрибут стоит вынести из `JSONB` в отдельный столбец?
8. Зачем зависимости `ProductService` вынесены в интерфейсы и что проверяет `Verify` в Moq?
9. Чем интеграционный тест отличается от unit-теста и какие задачи решает Testcontainers?

---

## Дополнительные задания (по желанию)

- Реализовать редактирование JSON-атрибутов выбранного товара через диалог и метод `UpdateAttributesAsync`.
- Добавить кэширование результатов поиска по атрибуту с тем же механизмом версий.
- Реализовать фильтрацию через `FindByFilterAsync` с несколькими парами ключ–значение (оператор `@>`).
- Вынести строки подключения в файл конфигурации `appsettings.json`.
- Добавить в таблицу журнал изменений с JSONB-снимком атрибутов до и после изменения.
- Покрыть слой сервисов unit-тестами на xUnit с моками (Moq) без реальных PostgreSQL и Redis (см. раздел «Дополнительное задание: unit-тесты с моками (xUnit + Moq)»).
- Покрыть взаимодействие с реальными PostgreSQL и Redis интеграционными тестами на xUnit + Testcontainers (см. раздел «Дополнительное задание: интеграционные тесты (xUnit + Testcontainers)»).
