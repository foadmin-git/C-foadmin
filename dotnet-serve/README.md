# Foadmin

<p align="center">
    <h3 align="center">Foadmin - 现代化企业级后台管理系统</h3>
</p>

<p align="center">
    <a href="https://www.foadmin.com" target="_blank">🏠 官网</a> &nbsp;|&nbsp;
    <a href="https://www.foadmin.com/docs" target="_blank">📖 官方文档</a> &nbsp;|&nbsp;
    <a href="https://demo.foadmin.com" target="_blank">🎮 在线演示</a>
</p>

---

### ✨ 项目简介

Foadmin 是一款现代化的企业级后台管理系统，基于 **Vue 3** 和 **.NET 10（ASP.NET Core Web API）** 构建，提供管理前端（`admin`）、.NET 后端（`dotnet-serve`）与 MySQL 初始化脚本，开箱即用。

### 🛠️ 技术栈

| 层级 | 技术 | 说明 |
|:---:|:---:|:---|
| 前端框架 | Vue 3 + Vite 7 | 渐进式 JavaScript 框架 |
| UI 组件 | Element Plus | 基于 Vue 3 的组件库 |
| CSS 方案 | Tailwind CSS | 原子化 CSS 框架 |
| 图表 | ECharts | 数据可视化图表库 |
| 富文本 | WangEditor | 轻量级 Web 富文本编辑器 |
| 后端语言 | C# / .NET 10 (LTS) | 跨平台运行，支持 Linux / Windows |
| Web 框架 | ASP.NET Core Web API | Controller 模式，Kestrel 服务器 |
| 数据访问 | Dapper + MySqlConnector | 轻量高性能微 ORM |
| 数据库 | MySQL | 关系型数据库（utf8mb4） |
| 认证 | JWT | HS256 / HS384 / HS512 无状态令牌认证 |
| 定时任务 | Cronos | Cron 表达式调度器 |
| 邮件 | MailKit | SMTP 邮件发送 |
| 密码 | BCrypt.Net-Next | BCrypt 密码校验 |

### 📁 项目目录

```
C-foadmin/
├── admin/         # 后台模板（Vue 3 + Element Plus 管理前端）
├── dotnet-serve/  # .NET 服务端（ASP.NET Core，默认监听 :8012）
└── mysql/         # 数据库初始化脚本（foadmin.sql）
```

| 目录 | 说明 |
|:---|:---|
| `admin/` | 后台前端模板，Vite 构建，开发与生产均通过 `/api` 访问后端接口 |
| `dotnet-serve/` | .NET 服务端，配置文件为同目录 `.env`，上传文件默认存放在 `./runtime/uploads`（可在系统配置的 `upload_path` 修改） |
| `mysql/` | `foadmin.sql`：初始化库表结构与基础数据，导入到 MySQL 的 `foadmin` 数据库 |

### 🚀 快速开始

#### 环境要求

- .NET 10 SDK（仓库可选内置 `.dotnet` 目录，命令示例使用 `.\.dotnet\dotnet.exe`；系统已安装 .NET 10 SDK 时直接用 `dotnet` 即可）
- Node.js 18+
- MySQL 8.0+（5.7 亦可，需 utf8mb4）

#### 1. 导入数据库

创建 `foadmin` 数据库（字符集 `utf8mb4`），导入 `mysql/foadmin.sql`：

```bash
mysql -u root -p -e "CREATE DATABASE IF NOT EXISTS foadmin DEFAULT CHARACTER SET utf8mb4;"
mysql -u root -p foadmin < mysql/foadmin.sql
```

> 初始化数据自带默认账号 `admin`（管理员）和 `demo`（演示账号），首次登录后请尽快修改密码。

#### 2. 配置服务端

复制 `dotnet-serve/.env.example` 为 `dotnet-serve/.env` 后编辑：

```dotenv
MYSQL_DSN=用户名:密码@tcp(127.0.0.1:3306)/foadmin?charset=utf8mb4&parseTime=True&loc=Local
JWT_SECRET=请填固定的随机字符串，建议32位以上
JWT_ALGO=HS256
CORS_ORIGINS=http://localhost:5173,http://127.0.0.1:5173
APP_PORT=8012
```

- `MYSQL_DSN`：数据库连接串，支持 `用户名:密码@tcp(host:port)/foadmin?charset=utf8mb4&parseTime=True&loc=Local` 格式，也支持 .NET 连接串（如 `Server=127.0.0.1;Port=3306;Database=foadmin;User ID=用户名;Password=密码;`）
- `JWT_SECRET`：留空时每次启动随机生成，会导致重启后登录态全部失效，生产环境务必设置固定值
- `JWT_ALGO`：可选 `HS256` / `HS384` / `HS512`
- `CORS_ORIGINS`：允许跨域的来源，多个用英文逗号分隔（也支持 JSON 数组写法 `["..."]`）
- `APP_PORT`：监听端口，默认 `8012`
- 启动时依次读取「当前工作目录/.env」和「程序所在目录/.env」，已存在的环境变量优先（不覆盖）；支持 `export ` 前缀与成对引号
- `.env` 含数据库密码等敏感信息，已加入 `.gitignore`，不会被提交；配置模板见 `dotnet-serve/.env.example`

#### 3. 编译后端（dotnet-serve）

在仓库根目录执行：

```powershell
# 发布（Windows 开发机）
.\.dotnet\dotnet.exe publish dotnet-serve\dotnet-serve.csproj -c Release -o dotnet-serve\publish
```

- 发布产物在 `dotnet-serve\publish\`，包含 `dotnet-serve.dll`、依赖 DLL、`deps.json`、`runtimeconfig.json` 等；**上传时需上传整个目录**，并把 `.env` 放进该目录
- 仅需编译不发布：`.\.dotnet\dotnet.exe build -c Release dotnet-serve\dotnet-serve.csproj`

在 Linux 服务器本机编译：

```bash
# 1. 安装 .NET 10 SDK（已安装可跳过）
curl -sSL https://dot.net/v1/dotnet-install.sh -o /tmp/dotnet-install.sh
sudo bash /tmp/dotnet-install.sh --channel 10.0 --install-dir /usr/share/dotnet
sudo ln -sf /usr/share/dotnet/dotnet /usr/local/bin/dotnet
dotnet --list-sdks        # 确认有 10.0.x

# 2. 进入源码目录并发布（例如源码在 /www/wwwroot/C-foadmin/dotnet-serve）
cd /www/wwwroot/C-foadmin/dotnet-serve
dotnet publish dotnet-serve.csproj -c Release -o /www/wwwroot/dotnet-serve/out
```

> restore 阶段需要访问 NuGet（nuget.org）；服务器网络慢时可加国内镜像源，例如 `dotnet nuget add source https://mirrors.huaweicloud.com/repository/nuget/v3/index.json -n huaweicloud`。

#### 4. 部署与启动（Linux）

**方式一：宝塔面板「Net项目」（推荐）**

1. 「网站」→「Net项目」→「.Net环境管理」安装 .NET 10
2. 把发布产物目录上传到服务器（如 `/www/wwwroot/dotnet-serve/out`），并在其中放入 `.env`
3. 「添加 .Net 项目」：

| 字段 | 填写 |
|:---|:---|
| 项目名称 | `dotnet-serve` |
| 运行路径 | `/www/wwwroot/dotnet-serve/out` |
| 启动命令 | `dotnet dotnet-serve.dll` |
| 项目端口 | `8012` |
| Net版本 | `10.0.x` |
| 开机启动 | 勾选 |
| 启动用户 | `www` |

4. 授权目录：`chown -R www:www /www/wwwroot/dotnet-serve`（保证上传目录 `runtime/uploads` 可写）
5. 在项目「设置」里配置域名管理 / 外网映射（Nginx 反代到 `http://127.0.0.1:8012`）与 SSL
6. 验证：`curl http://127.0.0.1:8012/api/health` 返回 `{"status":"ok"}` 即启动成功

**方式二：systemd 守护**

`/etc/systemd/system/dotnet-serve.service`：

```ini
[Unit]
Description=dotnet-serve (Foadmin API)
After=network.target

[Service]
Type=simple
User=www
Group=www
WorkingDirectory=/www/wwwroot/dotnet-serve/out
ExecStart=/usr/share/dotnet/dotnet /www/wwwroot/dotnet-serve/out/dotnet-serve.dll
Restart=always
RestartSec=3

[Install]
WantedBy=multi-user.target
```

```bash
sudo systemctl daemon-reload && sudo systemctl enable --now dotnet-serve
sudo systemctl status dotnet-serve
```

**Nginx 反向代理**

```nginx
location /api/ {
    proxy_pass http://127.0.0.1:8012;
    proxy_http_version 1.1;
    proxy_set_header Host $host;
    proxy_set_header X-Real-IP $remote_addr;
    proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
    proxy_set_header X-Forwarded-Proto $scheme;
    client_max_body_size 200m;   # 媒体上传、文档转换需要调大
}
```

> 服务只提供 `/api/...` 接口，直接访问根路径 `/` 返回 404 属正常现象，请用 `/api/health` 验证。
>
> 转换接口（`/api/convert/*`）需要服务器安装 LibreOffice（`soffice`）以及 `pdftoppm` / `gs` / `convert` 之一，例如 Ubuntu：`sudo apt-get install -y libreoffice poppler-utils ghostscript imagemagick`。

#### 5. 前端（admin）

```bash
cd admin
npm install

# 本地联调 VITE_API_BASE 设为 http://127.0.0.1:8012，同域部署设为 /
npm run dev
```

生产构建：

```bash
npm run build
```

产物在 `admin/dist/`，上传到站点根目录即可；Nginx 需配置前端 history 路由回退（`try_files $uri $uri/ /index.html;`），并将 `/api/` 反向代理到 `http://127.0.0.1:8012`。

### 🧩 功能模块

- 认证与个人中心：登录（限流、失败锁定）、刷新令牌、个人资料
- 权限管理：用户、角色、权限、组织、层级、动态菜单
- 系统管理：数据字典、系统配置、定时任务（Cron 调度与执行日志）、系统信息
- 媒体库：上传、目录、标签、回收站、重命名、批量操作、预览与下载
- 邮件：SMTP 连接测试、发送邮件、模板发送（重置密码 / 欢迎 / 系统通知 / 验证码）
- 日志：登录日志、审计日志
- 文档转换：DOCX / PDF / PPTX 转 HTML 与图片
- 健康检查：`GET /api/health`

### 📚 使用说明

开发文档：[https://www.foadmin.com/docs](https://www.foadmin.com/docs)

### 💬 交流群

我们刚建立了一个 QQ 交流群：**1031525635**

欢迎大家加入，一起讨论、一起前行！
