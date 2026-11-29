<div align="center">
  <img src="docs/logo.png" alt="همزة وصل - Hamzet Wasl" width="240">

# همزة وصل · Hamzet Wasl — Backend

**منصة تربط ذوي الهمم بالمتطوعين والجمعيات والشركات**<br>
A platform that connects people with disabilities with volunteers, associations and companies.

[![CI](https://img.shields.io/badge/CI-passing-12A4A4?style=flat-square)](https://github.com/mohamedtahaalzoghbi/Hamzet-Wasl-Backend/actions/workflows/ci.yml)
[![Tests](https://img.shields.io/badge/tests-330-12A4A4?style=flat-square)](#-الاختبارات--tests)
[![.NET](https://img.shields.io/badge/.NET-10-0F4C81?style=flat-square)](#-التقنيات--tech-stack)
[![OpenAPI](https://img.shields.io/badge/OpenAPI-3.0.4-12A4A4?style=flat-square)](docs/openapi.json)
[![Tables](https://img.shields.io/badge/SQL%20tables-73-0F4C81?style=flat-square)](db/Hamzet_Wasl_Schema_v2.sql)

`REST API` · `.NET 10` · `SQL Server` · `Clean Architecture` · `JWT` · `SignalR`

</div>

---

## 🧭 فكرة المشروع · The idea

<div dir="rtl">

كثير من ذوي الهمم يجدون صعوبة في الوصول إلى مساعدة موثوقة وإلى فرص عمل مناسبة لاحتياجاتهم،
وكثير من المتطوعين والجمعيات والشركات يريدون أن يساعدوا لكن لا يجدون طريقاً منظماً وآمناً لذلك.
**همزة وصل** تجمع الطرفين في مكان واحد:

- **مستخدم من ذوي الهمم** يحدد احتياجاته وإعدادات الإتاحة التي تناسبه، ويطلب مساعدة (عن بُعد أو ميدانية)، ويتصفح فرص العمل المرتّبة حسب ملاءمتها له.
- **متطوع** يُراجَع ويُقبَل أولاً (بريد، هاتف، مستندات، مقابلة، اختبار توعية)، ثم يقدّم عروض مساعدة.
- **جمعية أو شركة** تُراجَع من الإدارة، ثم تنشر وظائف ومنشورات وتتواصل مع المجتمع.
- **أدمن** يراجع المتطوعين والمنظمات ويدير الأمان والبلاغات.

هذا المستودع هو **واجهة الـ Backend**: كل قواعد العمل والصلاحيات والبيانات، وتتصل بها تطبيقات الموبايل (Flutter) والويب عبر REST و WebSocket.

</div>

> People with disabilities often struggle to find trusted help and jobs that fit their needs, while
> volunteers, associations and companies want to help but have no safe, organized way to do it.
> Hamzet Wasl puts both sides in one place. This repository is the Backend: all business rules,
> permissions and data, exposed as a REST API plus real-time channels.

---

## 👥 الأدوار · Roles

| الدور · Role | من هو · Who | أبرز ما يفعله · What they do |
|---|---|---|
| `disabled_user` | شخص من ذوي الهمم · a person with a disability | ملف إتاحة (`/me/accessibility`)، طلبات مساعدة، وظائف مرتّبة بالملاءمة، أدوات تواصل (عبارات سريعة)، بلاغات أمان، SOS |
| `volunteer` | متطوع · volunteer | ملف ونطاق خدمة، تحقق متعدد الخطوات، اختبار توعية، عروض مساعدة وتأكيدها، دردشة الطلب |
| `association` | جمعية · association | ملف منظمة ومستندات ومراجعة، وظائف ومنشورات، متابعون |
| `company` | شركة · company | نفس صلاحيات الجمعية مع وظائف وتوظيف |
| `shop` | محل متاح · accessible shop | تعريف بمكان متاح ضمن الدليل (`/shops`) |
| `admin` | إدارة · admin | مراجعة المتطوعين والمنظمات، البلاغات، الحظر والإيقاف، التدقيق (`/admin/*`) |

الأدمن يُنشأ بالبذر فقط ولا يمكن التسجيل به من الخارج.

---

## ✨ المزايا · Main features

- **المصادقة والحساب**: تسجيل بخطوتين مع OTP، Google sign-in، JWT قصير العمر مع refresh متدوّر (إعادة استخدام توكن قديم تُلغي كل الجلسات)، 2FA بتطبيق مصادقة مع رموز استرداد، قفل الحساب بعد محاولات فاشلة، حذف الحساب وحظره.
- **الإتاحة**: ملف إتاحة يدمج الفئات المتعددة وتفضيلات المستخدم في `effectivePreset` محسوب، وليس تخزيناً فقط.
- **طلبات المساعدة**: المتطوع يقدّم عرضاً، والطالب يختار، **والمتطوع يؤكد** (`/confirm`) قبل فتح الدردشة. ثم بدء الطلب وإكماله والتقييم.
- **تحقق المتطوعين**: بريد، هاتف، مستندات هوية، مقابلة بحجز موعد، واختبار توعية يصحَّح على الخادم، مع مراجعة الأدمن.
- **المنظمات**: رفع المستندات، تقديم للمراجعة، قرار الأدمن، إشعار لحظي.
- **الوظائف والمجتمع**: وظائف مرتّبة بالملاءمة (`score` و`reasons`)، تقديم، منشورات، تفاعل، متابعة المنظمات، دردشة مباشرة، مجتمعات حسب الدور.
- **الأماكن والدليل**: أماكن بعوائق، دليل جهات، محلات، بحث جغرافي بنطاق خدمة المتطوع.
- **الإشعارات اللحظية**: SignalR على `/hubs/notifications`، و WebSocket لدردشة الطلب على `/ws/conversations/{requestId}`.
- **الإدارة**: لوحة أدمن، سجل تدقيق للإضافة فقط (append-only)، تنظيف تلقائي لأدلة التحقق بعد مدة الاحتفاظ.

---

## 🧱 التقنيات · Tech stack

| الطبقة | التقنية | ملاحظة |
|---|---|---|
| Runtime | **.NET 10** (`net10.0`) | `Nullable` و `ImplicitUsings` |
| Web API | ASP.NET Core | Controllers + Middleware + Filters |
| Architecture | **Clean Architecture** | `Api → Application → Domain` و `Infrastructure → Application → Domain` |
| Database | **SQL Server** | 73 جدولاً في `db/Hamzet_Wasl_Schema_v2.sql`، بلا EF migrations |
| ORM | Entity Framework Core 10 | ملف SQL هو مصدر الحقيقة، وتطابقه يُختبر آلياً |
| Auth | ASP.NET Core Identity + JWT Bearer | Access 15 دقيقة · Refresh 30 يوماً مع تدوير · Google ID token |
| Validation | FluentValidation 12 + فلتر تحقق موحّد | رسائل عربية وأكواد أخطاء ثابتة |
| Realtime | SignalR + WebSocket | إشعارات ودردشة |
| Cache | `IDistributedCache` | ذاكرة محلية في التطوير، Redis اختياري في الإنتاج |
| API docs | Swashbuckle (OpenAPI 3.0.4) | يُصدَّر آلياً إلى `docs/openapi.json` |
| Logging | Serilog | Console + File، بدون بيانات شخصية |
| CI | GitHub Actions | بناء + اختبارات + CodeQL + gitleaks + تطابق OpenAPI |
| Deploy | Docker (`Dockerfile`) | مضبوط لـ Render، انظر [`docs/RENDER_DEPLOYMENT.md`](docs/RENDER_DEPLOYMENT.md) |

عقد الـ API: غلاف واحد `{ success, data, error, traceId }`، أسماء `camelCase`، أوقات UTC، وأكواد أخطاء ثابتة. التفاصيل في [`docs/API_CONTRACT.md`](docs/API_CONTRACT.md).

---

## 🚀 التشغيل · Getting started

### المتطلبات

| الأداة | الإصدار |
|---|---|
| .NET SDK | `10.0.x` |
| SQL Server | LocalDB للتطوير أو SQL Server 2019+ |
| sqlcmd / SSMS | اختياري |

### 1) استنساخ المشروع

```bash
git clone https://github.com/mohamedtahaalzoghbi/Hamzet-Wasl-Backend.git
cd Hamzet-Wasl-Backend
```

### 2) قاعدة البيانات

المخطط المرجعي هو `db/Hamzet_Wasl_Schema_v2.sql` (73 جدولاً مع قيود CHECK و Foreign keys).
**لو تركت الـ API يقلع على قاعدة فارغة فسيطبّق المخطط تلقائياً**، ويضيف تغييرات الإصدارات الجديدة عند كل
تشغيل (`SchemaUpgrades`، idempotent). السكربتات اليدوية في `db/migrations/` مطلوبة فقط لقاعدة قديمة:

```powershell
sqlcmd -S "(localdb)\MSSQLLocalDB" -d HamzetWasl -i db\Hamzet_Wasl_Schema_v2.sql
sqlcmd -S "(localdb)\MSSQLLocalDB" -d HamzetWasl -i db\migrations\<migration-file>.sql
```

### 3) الإعدادات (مهم)

المستودع **لا يحتوي أي أسرار**. انسخ القالب إلى ملف محلي مُتجاهَل في Git:

```powershell
copy src\HamzetWasl.Api\appsettings.Development.example.json src\HamzetWasl.Api\appsettings.Development.json
```

| المفتاح (أو `Section__Key` كمتغير بيئة) | الوصف |
|---|---|
| `ConnectionStrings:DefaultConnection` | اتصال SQL Server |
| `Jwt:SigningKey` | مفتاح توقيع التوكن، 32 حرفاً عشوائياً على الأقل |
| `Storage:SigningKey` | مفتاح توقيع روابط الملفات، 32 حرفاً على الأقل |
| `Otp:HashKey` | مفتاح hash لأكواد OTP |
| `Seed:AdminEmail` و `Seed:AdminPassword` | أول حساب أدمن، بكلمة مرور قوية (12 حرفاً فأكثر خارج Development) |
| `Cors:AllowedOrigins:0` | أصل الويب المسموح، وبدونه تُرفض طلبات المتصفح |
| `Swagger:Enabled` | تشغيل Swagger خارج Development |

ولّد القيم عشوائياً وخزّنها في `dotnet user-secrets` أو متغيرات البيئة فقط. التطبيق يرفض الإقلاع في الإنتاج
بمفاتيح ضعيفة أو placeholders. للإنتاج استخدم `appsettings.Production.example.json` كقالب.

### 4) التشغيل

```bash
dotnet restore HamzetWasl.slnx
dotnet run --project src/HamzetWasl.Api
```

| الرابط | الغرض |
|---|---|
| `http://localhost:5153/swagger` | Swagger UI (في Development) |
| `http://localhost:5153/swagger/v1/swagger.json` | مستند OpenAPI |
| `http://localhost:5153/health` | فحص الصحة |
| `http://localhost:5153/hubs/notifications` | SignalR (يتطلب Bearer token) |

على Windows: `tools\start-api.ps1` يبني ويشغّل ويفتح Swagger، و`tools\create-shortcuts.ps1` ينشئ اختصاراً على سطح المكتب.

### 5) Docker

```bash
docker build -t hamzet-wasl-backend .
docker run -p 8080:8080 --env-file <your-env-file> hamzet-wasl-backend
```

### 6) حسابات العرض (اختياري)

`tools\seed-demo-accounts.ps1` ينشئ حسابات جاهزة للعرض (متطوع وجمعية وشركة وذوي همم). كلمة المرور الافتراضية
داخل السكربت ويمكن تغييرها بـ `-Password`. لا تشغّله على خدمة فيها مستخدمون حقيقيون.

---

## 🧪 الاختبارات · Tests

```bash
dotnet test HamzetWasl.slnx -c Release
```

| المجموعة | العدد | ماذا تغطي |
|---|---|---|
| Unit | **220** | قواعد العمل، الـ validators، التوكنات، الإتاحة، الملفات، **تطابق المخطط مع EF**، تدفق التحقق |
| Integration | **110** (3 متخطاة) | تدفقات HTTP كاملة على SQL Server حقيقي: التسجيل، الرفع، المراجعة، الإشعارات، الصلاحيات، حد المعدل، 2FA، تأكيد المتطوع، IDOR |

اختبارات التكامل تنشئ قاعدة مؤقتة `HamzetWasl_IT_<guid>` وتحذفها بعد الانتهاء. على جهاز بدون LocalDB:

```bash
export HW_TEST_SQL_SERVER=localhost,1433
export HW_TEST_SQL_USER=sa
export HW_TEST_SQL_PASSWORD="<your-password>"
```

الـ CI يشغّلها كلها على حاوية SQL Server 2022، ويفحص أيضاً: تحذيرات البناء كأخطاء، الحزم المعرّضة للثغرات، CodeQL، gitleaks، وتطابق `docs/openapi.json` مع الـ API.

---

## 📚 التوثيق · API docs and guides

| الملف | المحتوى |
|---|---|
| [`docs/openapi.json`](docs/openapi.json) | مستند OpenAPI 3.0.4 المُصدَّر من الـ API |
| [`docs/API_CONTRACT.md`](docs/API_CONTRACT.md) | العقد الكامل لكل نقطة نهاية |
| [`docs/FRONTEND_HANDOFF.md`](docs/FRONTEND_HANDOFF.md) | دليل مطوّر الواجهة: المصادقة، OTP، الرفع |
| [`docs/RUNBOOK.md`](docs/RUNBOOK.md) | البناء والتشغيل والتحقق |
| [`docs/RENDER_DEPLOYMENT.md`](docs/RENDER_DEPLOYMENT.md) | النشر على Render |
| [`docs/security-manual-steps.md`](docs/security-manual-steps.md) | خطوات أمان يدوية قبل النشر |
| [`docs/README.md`](docs/README.md) | **فهرس كل ملفات `docs/`** |

---

## 🗂 بنية المستودع · Repository structure

```
HamzetWasl.slnx                   الحل (Solution)
Dockerfile                        صورة الإنتاج (منفذ 8080 + HEALTHCHECK)

src/
├── HamzetWasl.Domain/            الكيانات وقواعد العمل، بلا اعتماديات خارجية
├── HamzetWasl.Application/       DTOs، الواجهات، الـ Validators
├── HamzetWasl.Infrastructure/    DbContext، الخدمات، Identity، SchemaUpgrades، البذر
└── HamzetWasl.Api/               Controllers، Middleware، OpenAPI، SignalR، الأمان
tests/
├── HamzetWasl.UnitTests/         قواعد العمل، الـ validators، تطابق المخطط
└── HamzetWasl.IntegrationTests/  تدفقات HTTP على SQL Server
db/
├── Hamzet_Wasl_Schema_v2.sql     المخطط المرجعي، مصدر الحقيقة
└── migrations/                   ترقية القواعد القديمة (idempotent)
docs/                             التوثيق + openapi.json + الشعار (انظر docs/README.md)
design/                           مخططات ERD وتصدير Figma والمقترح (انظر design/README.md)
tools/                            سكربتات التشغيل وحسابات العرض
```

---

## 🔐 الأمان · Security notes

- **لا أسرار في المستودع**: ملفات الإعدادات الحقيقية مُتجاهَلة في Git، و gitleaks في الـ CI يفشل عند أي credential.
- **المفاتيح**: `Jwt`، `Storage`، `Otp` تُرفض إن كانت ضعيفة أو placeholders خارج Development.
- **الرفع والملفات**: الرفع يتطلب تسجيل دخول وله حد ساعي، والملفات الخاصة بروابط موقّعة تنتهي بعد 10 دقائق (`GET /api/v1/files/link`) لصاحب الملف أو الأدمن فقط، مع فحص نوع الملف بالبصمة الثنائية.
- **حدود المعدل**: حد عام لكل مستخدم أو IP، وحد أشد للكتابة والمصادقة، وحدود على WebSocket.
- **الجلسات**: تدوير refresh، وإعادة استخدام توكن قديم تُلغي كل الجلسات، وقفل الحساب بعد 5 محاولات فاشلة لـ 15 دقيقة.
- **المتصفح**: CORS بقائمة سماح فقط، و HSTS و CSP و Permissions-Policy، و Swagger مقفول خارج Development إلا بإعداد صريح.
- **لا PII في اللوج**: لا تُكتب الطلبات ولا البريد ولا الهاتف ولا التوكنات.
- **OTP للعرض**: يوجد خيار كود OTP ثابت لبيئة العرض فقط، ويحتاج تفعيلاً صريحاً في الإنتاج ويُحذَّر منه عند الإقلاع. يُغلق قبل أي مستخدم حقيقي.
- **قبل المستخدمين الحقيقيين**: ارفع حد كلمة المرور إلى 10 وفعّل قائمة كلمات المرور الشائعة، واربط مزود SMS وبريد حقيقي، وانقل التخزين إلى قرص دائم أو object store. التفاصيل في [`docs/security-manual-steps.md`](docs/security-manual-steps.md).

---

## 🤝 المساهمة · Contributing

الـ commits بأسلوب Conventional Commits (`feat:`, `fix:`, `docs:`, `test:`). كل تغيير يمر على CI قبل الدمج، ومن يغيّر الـ API يعيد تصدير `docs/openapi.json` (الـ CI يفحصه).
