# 苍霞乐跑 · 工程目录

> **旧版已归档（2026-12-10）**
>
> 「客户端 + 中转服务端」架构停止使用，源码与产物在 `_archive/v2.9.1/`。
> 服务端进程已停止并取消开机自启。
>
> 现行版本改为纯本地直连，两个并列的包：

| 目录 | 说明 | 登录态来源 |
|---|---|---|
| `cxlp-local/` | 本地版，纯 HTTP 直连 | 手动粘贴 `loginData` 或填 `uid + token` |
| `cxlp-wx/` | 注入版，frida + CDP 调试桥 | 自动从微信小程序读取 |

两包的跑步、成绩、定时功能完全一致，按需二选一。各自有 `README.md`、
`docs/使用说明.md`、`docs/操作手册.md`（包内）。

---

## 目录

```
乐跑协议/
├─ README.md              本文件（工程说明）
├─ cxlp-local/            本地版（现行）
├─ cxlp-wx/               注入版（现行）
├─ docs/
│   ├─ 操作手册.md         两包通用操作手册（12 章）
│   ├─ 01-protocol.md     协议：加密与签名
│   ├─ 02-endpoints.md    接口清单
│   ├─ 03-runflow.md      跑步流程与轨迹格式
│   ├─ 05-changelog.md    变更记录
│   └─ ...                历史技术文档
├─ _archive/              旧版留存
│   ├─ README.md          归档说明
│   └─ v2.9.1/
│       ├─ client/        旧客户端产物
│       ├─ scripts/       旧客户端源码
│       └─ server/        旧服务端
├─ assets/                图标源文件
├─ examples/              示例
└─ native/                C 验证器（历史）
```

## 两个包的结构

```
cxlp-local/                    cxlp-wx/
├── main.py                    ├── main.py
├── core/                      ├── core/              相同
│   ├── protocol.py            协议：AES-128-CBC、MD5 签名、接口表
│   ├── oss.py                 轨迹提交（OSS V1 签名 + STS）
│   ├── track.py               轨迹生成：跑道几何、AR(1) 误差、序列化
│   ├── runner.py              一次完整提交
│   ├── stats.py               成绩查询
│   └── account.py             登录态存储与验活
├── ui/app.py                  界面
├── assets/                    图标
└── docs/                      使用说明 + 操作手册

                              └── wxkit/              仅注入版
                                  ├── wmpf.py         frida 注入 + WS 服务
                                  ├── cdp.py          CDP 客户端
                                  ├── proto.py        调试消息编解码
                                  ├── auth.py         grab / renew
                                  └── assets/         hook.js、autodetect、偏移缓存
```

## 技术要点

**协议**（两包共用，`core/protocol.py`）

```
请求  {ostype: 5, data: Base64(AES-128-CBC(JSON))}
签名  MD5(排序后的 key+value 拼接 + salt)
响应  status == 1 → JSON.parse(Decrypt(data.data))
```

**轨迹**（`core/track.py`）

```
几何   跑区矩形内缩 12~18 m，四角圆弧半径 30~38 m
采样   2 秒一点，速度带每圈正弦起伏
误差   GPS 用 AR(1) 模拟，稳态幅度 1.2~2.6 m
格式   点对象数组 a/o/s/p/b/c/d/e/l，与小程序一致
```

**提交顺序**

```
对时 → 前置校验 → 参数计算 → 存储凭证
→ 生成轨迹 → 提交轨迹 → 提交记录 → 陀螺仪
```

## 运行

```bash
# 本地版
cd cxlp-local && pip install -r requirements.txt && python main.py

# 注入版
cd cxlp-wx && pip install -r requirements.txt && python main.py
```

详细操作见 `cxlp-local/docs/操作手册.md`（注入版同）。

## 免责声明

本工具仅供个人学习与技术研究使用。

1. **风险自负**：使用者应自行遵守所在学校的规章制度与考核要求。因使用本工具产生的任何后果（成绩认定、纪律处理、账号受限等）由使用者本人承担。
2. **无担保**：本工具按「现状」提供，不保证功能完整、结果准确或持续可用。学校服务端或微信任何变更都可能导致失效。
3. **数据责任**：登录态属于使用者本人账号，请自行妥善保管，不要分享给他人。
4. **禁止商业使用**：不得用于出售、出租、代跑等任何营利行为。

## 使用条款

- 禁止修改后以任何形式重新分发（含改名、打包进其他软件、上传第三方平台）
- 禁止将本工具或其衍生品用于批量代跑、对外提供服务
- 分发范围仅限作者指定渠道，转交他人使用视为违反本条款
