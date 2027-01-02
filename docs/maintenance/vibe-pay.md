# 支付宝在线付款已移除

## 当前状态

操作者已放弃支付宝在线付款，不再推进基础网页收款、即刻收、商品签约或权限开通。本文只保留退出记录，不是继续接入计划。

- 主源码删除支付服务、支付结果/账号快照、二维码购买分支、自助购买控件及兼容窗口，移除门面/接口/端点中的在线付款入口；PostAlipayAsync恢复只调用固定登录端点，不接受支付端点参数。
- ContactWindow 恢复单页会员介绍：Window_Loaded / Refresh_Click → RefreshAsync → MembershipOfferService.LoadAsync → MembershipOffer.Validate → RenderOfferAsync → NoticeHtmlView.ShowAsync；原人工付款码、联系方式、备用说明、运行时安装与关闭取消/释放逻辑保留。窗口不发起支付或自动查询权益。
- 官网唯一源码 D:/img/cloudflare/cf-admin 删除在线支付沙箱脚本、SDK及64个依赖包、独立沙箱凭证/订单记录、即刻收服务/协议/测试、商品创建迁移、支付返回页和函数配置。没有新建工程副本或测试脚本。
- Supabase xndazekofkznjnxguvys：支付函数 canvas-vibe-pay 已删除；支付专用 Secret 不存在。已应用 remove_online_payment 清理迁移，删除两个支付专用 RPC 及空的 vibe_pay_entitlements 表，无 CASCADE；本地保留同一清理迁移供重放。
- 清理前后 users=33、licenses=33、devices=30，三表内容校验值相同；未调整用户、会员有效期、设备或支付宝登录关系。保留登录/绑定的 ALIPAY 凭证与 canvas-auth-alipay、canvas-alipay-admin 服务。
- 本机16676沙箱已停止，远端支付函数访问返回404。未生成或安装桌面发布包，未升版、提交、推送或部署官网；已安装程序/旧发布包不是本次主源码结果。

## 验证

主工程 dotnet build ImageColorChanger.csproj --no-restore -v minimal 成功，0错误、2条既有WFAC010。人工会员介绍与支付宝登录专项使用现有测试及缓存PGlite，146项通过；初次未指定PGlite只执行了非数据库用例，随后补齐显式模块重跑。官网现有全量测试355项通过、0失败/跳过。主程序集实际ContactWindow的备用页面在980/700宽度离屏渲染并目视检查通过，刷新/关闭可见、无购买控件/标签页，关闭释放状态通过；该fixture未加载真人付款或客户设备。首次离屏宿主缺主程序集资源上下文，修正验证宿主后通过，主程序无需据此改资源加载。

旧obj中的支付生成C#已移除；obj/Release/net8.0-windows/UI/VibeMembershipWindow.baml为旧Release生成缓存，本轮删除命令被执行环境拦截而暂留，不参与当前Debug构建。旧Release/历史验证目录与已安装程序未当作当前源码或新交付。

## 保留入口

[会员介绍与后台下发](remote-configuration.md#会员开通窗口与后台下发当前主源码后台已部署)；[支付宝登录与绑定](alipay-login.md)。回退使用已有版本管理，不新建备份/源码副本，也不在后续任务中自动恢复已退出线路。
