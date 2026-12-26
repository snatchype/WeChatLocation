# 苍霞乐跑 · 注入版

福建理工大学「步道乐跑」本地自动化工具。与「本地版」的区别只有一个：**登录态自动获取**。

## 两个包的区别

| | 本地版 `cxlp-local` | 注入版 `cxlp-wx` |
|---|---|---|
| 登录态来源 | 手动粘贴 `loginData` 或填 `uid + token` | 自动从微信小程序读取 |
| 依赖 | requests / cryptography | 额外需要 `frida` |
| 原理 | 纯 HTTP | frida 注入 + CDP 调试桥 |
| 适用 | 不想动微信进程 | 想省事，接受注入 |

跑步、成绩、定时三块功能完全一致。

## 自动获取的原理

```
1  frida attach WeChatAppEx.exe（微信小程序宿主进程）
2  跑 autodetect 脚本扫出该版本的 hook 偏移（首次约 1~3 分钟，之后走缓存）
3  注入 hook：拦 AppletIndexContainer::OnLoadStart
     scene           → 1101
     websocket url   → ws://127.0.0.1:9421
     remote debug    → 1
4  本地监听 9421，小程序重新加载时连过来
5  把 WARemoteDebug 消息桥接成 Chrome DevTools Protocol
6  读 storage.user / loginData 拿到 uid 与 access_token
```

全程只读登录态，不改小程序代码、不写用户数据。

## 运行

```bash
pip install -r requirements.txt
python main.py
```

## 使用流程

1. 微信里打开「步道乐跑」小程序，**停留在前台**
2. 程序点「自动获取」
3. 注入完成后，在小程序里点左上角返回，再重新进入「步道乐跑」
4. 程序自动读到登录态并验证，显示姓名与学号

详细说明见 [使用说明](docs/使用说明.md)。

## 结构

```
main.py              入口
core/                协议、轨迹、提交、成绩、账号（与本地版一致）
  protocol.py        AES-128-CBC 报文、MD5 签名、接口表
  oss.py             轨迹提交（OSS V1 签名 + STS）
  track.py           轨迹生成
  runner.py          一次完整提交
  stats.py           成绩
  account.py         登录态存储与验活
wxkit/               调试桥
  wmpf.py            frida 注入 + WebSocket 服务
  cdp.py             CDP 客户端（evaluate / get_storage / login_code）
  proto.py           WMPF 调试消息编解码
  auth.py            grab（只读）/ renew（换新 token）
  assets/            hook.js、autodetect、版本偏移缓存
ui/app.py            界面
```

## 数据存放

| 名称 | 内容 |
|---|---|
| `accounts.json` | 登录态 |
| `timer.json` | 定时配置 |
| `wxkit/assets/config/addresses.<版本>.json` | 该微信版本的内存偏移（首次注入后生成） |

全部在本机程序目录，不向第三方发送。

## 注意事项

- **只在自己的设备上使用**。注入会修改微信小程序宿主的调试开关，属于进程级操作。
- 首次遇到新版微信需要 auto-detect，耗时 1~3 分钟；之后同版本走缓存，秒级完成。
- 部分安全软件会拦截 frida 的进程注入，可先退出安全软件或加白。
- 注入后如果小程序连不上，通常是没重新加载——返回一次再进入即可。

## 免责声明

本工具仅供个人学习与技术研究使用。

1. **风险自负**：使用者应自行遵守所在学校的规章制度与考核要求。因使用本工具产生的任何后果（成绩认定、纪律处理、账号受限等）由使用者本人承担。
2. **无担保**：本工具按「现状」提供，不保证功能完整、结果准确或持续可用。微信或学校服务端任何变更都可能导致失效。
3. **数据责任**：登录态属于使用者本人账号，请自行妥善保管，不要分享给他人。
4. **禁止商业使用**：不得用于出售、出租、代跑等任何营利行为。

## 使用条款

- 禁止修改后以任何形式重新分发（含改名、打包进其他软件、上传第三方平台）
- 禁止将本工具或其衍生品用于批量代跑、对外提供服务
- 分发范围仅限作者指定渠道，转交他人使用视为违反本条款
