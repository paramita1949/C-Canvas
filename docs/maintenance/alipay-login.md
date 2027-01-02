# 支付宝登录与账号绑定

## 当前对象与交付状态

- 主源码 D:/img/Canvas，主工程 ImageColorChanger.csproj；官网唯一源 D:/img/cloudflare/cf-admin。当前版本仍为6.1.9.2，未升版、安装、提交、推送或发布桌面安装包；Supabase与官网已部署。
- APP_ID=2017102709548464，固定回调 https://wx.019890311.xyz/api/auth/alipay/callback。平台当前已启用openid；原ijingdeng绑定已通过真人扫码迁移，旧标识绑定0条，后端仅OpenID已开启。
- 手机号采集已取消；当前不调用alipay.user.info.share、不读取或上传支付宝AES密钥，不等待mobile申请。历史号码/验证别名/密码数据保留。
- 当前源码已实现登录风格调整、醒目会员入口、后台支付宝管理/绑定列和OpenID双字段桥接。生产迁移、Secret和后端/官网部署已完成；平台真实扫码、升级灰度和客户设备仍待联调。
- 线上项目yongmu（xndazekofkznjnxguvys）已应用支付宝四项迁移、20270102210000_registration_trial_days、20270102220000_alipay_unbind和20270102233000_alipay_account_choice，配置RSA2 Secrets；环境/业务enabled=true、auto_register=true、require_openid=false。官网生产dc809727，后台实际显示配置就绪/已部署启用/RSA2已配置，绑定0条。原33账号/33许可/30设备保持。短期单项目部署访问已创建，有效至2027-01-03，不在文档保存明文。OpenID仍为接入验证，尚未填写白名单或字段回收。

## 登录界面与简化流程

- 顶部不显示软件名/产品图标，原生TabControl固定“扫码登录 / 账号登录”，默认扫码。白主面、深色文字、灰色分段切换、常规有边框输入和蓝色主按钮，统一8–12 DIP控件轮廓，不加动画/渐变/光晕。
- 扫码页已移除ScanConsent勾选框、_scanConsent字段、ScanConsent_Changed、consent_required分支和canComplete确认回调。用户只需扫描并在支付宝确认；软件查询到authorized后，已绑定身份直接登录；未知或已解绑身份显示账号选择，只有明确点击“创建账号并登录”才注册，后台auto_register开关仍决定是否开放创建。
- Window_Loaded / 切换 / 刷新 → BeginScanAsync → IAuthFacade.ScanAlipayAsync(showCode,progress,chooseAccount,token) → AuthServiceFacade → AuthService.RunAlipayAsync(bindAccount=false)。扫码登录start(presentation=qr,consent=false)只准备事务，ValidateAlipayAuthorizationUrl校验官方主机/APP_ID/scope/state/回调 → AlipayQrImage.Create(QRCoder1.6.0) → ScanQrImage。
- 客户端completion请求不再发送consent；handleAlipayRequest也无软件勾选门禁。真正授权条件始终由已验签的支付宝callback和私有事务authorized状态决定，pending事务不创建用户或session。
- _scanAttempt/_scanCancellation/_closed防止过期UI结果；_alipayOperation/_authenticationRevision防止旧身份结果。切换、刷新、关窗仍清码/取消事务，返回扫码生成新事务；ApplyLoginSuccessAsync仅使用IsCurrent复核，不删除签名许可/设备/会话校验。
- 正常扫码页“使用支付宝扫码”右侧新增32 DIP刷新图标（ToolTip/无障碍名称“刷新二维码”）；扫码成功选择页标题右侧显示同图标（“重新扫码”）。失败/过期仅保留码框内“刷新二维码”，不显示重复入口。ScanRetry_Click → BeginScanAsync → CancelScan取消旧事务/choice并清密码 → 新start/state/二维码；新结果由attempt保护，旧progress不影响新码。加载、确认身份、提交完成时禁用，选择账号和错误重试时恢复；手动刷新有2秒防连点，不绕过服务端原5分钟10次设备/30次IP限制。
- 重扫规则：pending且未到期的二维码可重复打开；已authorized的回调只返回已处理、不再次换码，completed不重复建账号或绑定。重新扫码生成独立授权事务，旧事务取消后旧手机回跳不会完成新事务；客户端/服务端仍为5分钟事务期限，不把单次auth_code复用。绑定窗口沿用“刷新二维码”，同步加载/确认/提交禁用及防连点。
- 刷新专项验证：当前主源码构建0错误/2既有WFAC010，WPF主题fixture33项通过（正常/过期/选择页重新扫码、旧progress保护、连点、加载/确认/提交禁用、绑定刷新、取消）；正常/选择/过期/绑定离屏图已目视核对，PNG仅指定visualizations。本轮无后端改动、无部署或替换运行中程序，真实手机重复扫码仍待操作者确认。
- 二维码框224 DIP，图像207 DIP，对当前固定OAuthURL为69模块×3px，以改善96 DPI小尺寸最近邻缩放。UI状态区保持加载/过期/失败和刷新，示例截图明确标fixture，未用假码掩盖服务未就绪。
- 登录页会员入口为独立“VIP会员 / 查看套餐与权益 / 开通会员”区域，正文后16 DIP接续，官网在其后，不用星号行把底部推远。该按钮打开既有会员购买窗口，未新增支付宝支付接口。
- UserCenter套餐区只保留名称、一行状态和开通/续费按钮，不堆设备信息或重复到期行。small_team/large_team映射小团队版/大团队版；trial且is_vip=false为免费试用，只显示剩余天数，悬停查看注册赠送天数和到期日。旧trial且is_vip=true显示VIP会员、剩余天数和实际到期日期（无到期日显示长期有效），不按设备数猜套餐。当前截图账号真实为is_vip=1/license_type=trial，数据库不自动改会员类型。

## 身份、绑定与OpenID迁移

- 官网callback.js公开转交固定Supabase canvas-auth-alipay，无管理员Cookie和D1身份源。state → canvas_alipay_claim → exchangeAuthorizationCode → alipay.system.oauth.token → RSA2原始JSON验签 → oauthIdentity；返回open_id优先、旧user_id兼容，双字段已验签时才带legacy_user_id，访问/刷新令牌不入库或回客户端。
- callback永远p_phone=null；新authorized RPC接受p_legacy_user_id，暂存桥接标识。客户端不提交旧新身份关系，也不按手机号/昵称合并。
- complete → canvas_alipay_resolve → canvas_alipay_complete_core → 同应用advisory锁 → 比较open_id/legacy_user_id对应用户：一致则在原user_id上迁移identity并保留legacy_user_id；两者落不同用户则identity_conflict，不合并、不重发会员。不对不同APP_ID做推断。
- OpenID-only未知身份遇到未迁移旧绑定时返回migration_required，避免重复注册；当前应用没有旧绑定、auto_register=true且用户明确选择创建时才新建。旧user_id匹配已有legacy字段可以选择原账号；仅OpenID选项在存在旧绑定时保存被阻止。
- 用户中心一级设备/第三方账号分开：第三方账号→绑定支付宝→AlipayAuthWindow→AuthorizeAlipayAsync→RunAlipayAsync(bindAccount=true)。客户端只发送presentation=qr、consent=bindAccount，当前会话token/硬件绑定原账号；软件内224 DIP框/207 DIP码，打开即生成，无额外勾选或电脑浏览器。手机确认后callback验签→status→complete绑定，保留原账号/密码/许可；刷新/关闭取消旧事务，attempt/CT保护迟到结果。
- 用户/许可/identity/device/session同事务；身份唯一键provider+APP_ID+subject_type+subject_id。新账号username为ali_随机标识，registration_provider=alipay；旧账户来源默认account，仅历史alipay_register审计可回填来源。
- 密码/支付宝共享canvas_issue_session，保持原14天session、禁用/锁定/会员与设备额度策略。返回经原签名许可与设备校验 → ApplyLoginSuccessAsync → 状态/持久化/心跳/通知事件。

## 后台管理

- public/Sxisng820-8382-xid.html新增“支付宝管理”导航与内容区，public/modules/alipay-admin.js渲染配置/统计/绑定账号/失败记录，错误近端反馈、修订冲突提示。用户列表新增注册来源、支付宝绑定、脱敏标识和最近登录，并可筛已绑定/未绑定/待查询。
- /api/admin/alipay → requireAdminAuth → service-role Supabase RPC。GET样式的action=get返回canvas_alipay_admin_snapshot和当前应用的绑定列表；action=set验证布尔字段/revision，登录启用需配置检测ready，canvas_alipay_admin_set行锁更新、记录审计，旧修订不覆盖新配置。
- 登录开关：ALIPAY_LOGIN_ENABLED为后端部署总开关，alipay_login_settings.enabled为管理员业务开关，两者均true才启用。auto_register独立控制首次创建，require_openid独立控制严格标识。配置表初始enabled=false，待部署完成后从后台启用，不默认打开未知服务。
- 配置检测由Pages服务端调用固定Supabase /canvas-alipay-admin，使用service-role并校验，不向浏览器返回密钥/token。仅返回APP_ID一致、密钥配置存在、callback一致、环境开关等白名单布尔；检测不是RSA实际授权或平台升级完成证明。
- 绑定事实只取当前APP_ID的user_external_identities；按已列出的用户每500个ID分批取，避免默认1000行上限导致错误“未绑定”。失败时列表返回alipay_bound=null→“待查询”，不会用D1记录当作未绑定。
- 注册来源用users.registration_provider，不按ali_用户名猜测；OpenID显示首尾脱敏，手机号明确未接入。后台未实现身份转移或密钥编辑；客户端已实现解绑，仅停用is_bound并保留归属，不删除账号/许可/密码。

## 手机号取消、初始密码与兼容

- 20270102180000取消迁移保留旧p_phone签名但忽略输入、verified_phone置空，canvas_alipay_attach_phone仅not_collected，不写新号码。历史users字段、验证号码索引及原密码保留；旧已验证号码别名仍可用密码登录，手填未验证号码不自动提升。
- 自动注册password_login_enabled=false，内部随机密码不作为客户已设密码。UserCenter设置登录密码 → LoginPasswordWindow → IAuthFacade/Facade/Service.SetAlipayLoginPasswordAsync → 先canvas_alipay_binding验会话/设备/绑定/未设密码 → PBKDF2 → canvas_alipay_set_password一次初始设置。
- 密码8–128字符、两次一致、提交防重复、关闭取消/清空PasswordBox；已有密码走原邮箱找回，不覆盖。手机采集取消不影响这一入口。
- Supabase为身份/密码权威源，D1仅保持既有注册/登录最佳努力镜像；不声称所有旧账号密码/身份都已实时镜像。

## 部署、回退与参考

- Secrets沿用APP_ID/应用私钥PKCS8/支付宝公钥/固定回调/登录总开关、原签名许可及响应签名，不新增手机密钥输入。ALIPAY_PHONE_ENABLED=false只关闭旧服务，新服务不读取该值。
- scripts/deploy-alipay-login.ps1默认只本地RSA核验。-Deploy才按20270102120000→20270102150000→20270102180000→20270102200000→20270102210000→20270102220000→20270102233000迁移，再通过--use-api部署alipay/verify/reset-password/canvas-alipay-admin及当前官网，不依赖本机Docker。取消采集迁移按history判断，避免重部署覆盖新版authorized签名；OpenID管理迁移按schema判断。部署保持总开关false，callback停用态核验后开启总开关，业务设置仍由后台控制；最终输出明确两种开关，未扫码不标记联调完成。
- 回退关闭后台enabled或ALIPAY_LOGIN_ENABLED保留账号密码，不恢复手机号采集、不删历史用户/identity/许可/密码；旧verify与auth-handlers成套恢复。平台灰度/字段回收仍需真实账号验证，不把源码迁移称为控制台升级完成。
- 参考成熟交互：[阿里云登录](https://account.aliyun.com/)、[官方扫码账密说明](https://help.aliyun.com/zh/account/step-2-log-in-to-your-alibaba-cloud-account)、[飞书桌面登录](https://www.feishu.cn/hc/zh-CN/articles/303520488692-%E7%99%BB%E5%BD%95%E5%92%8C%E9%80%80%E5%87%BA%E7%99%BB%E5%BD%95%E8%B4%A6%E5%8F%B7)、[支付宝OpenID升级](https://opendocs.alipay.com/common/0ai4nj)。UI Skills MCP baseline-ui/UI MAX PRO已核对；unslop署名Damir Sokolovsky、CC BY4.0，https://heydamir.design/unslop。支付宝矢量Ant Design Icons原始alipay-circle，MIT，源链接在样式。

## 验证与未验证

- 主工程构建0错误/2条既有WFAC010；当前源码不等于旧已安装程序。官网292项测试全部通过、0跳过，含未确认事务不完成、OpenID同账号迁移/冲突/缺桥阻止重复、后台身份鉴权/修订/配置检测/按500ID分批、手机号继续不采集。
- Deno对alipay、verify、reset-password、canvas-alipay-admin四入口类型检查通过；部署PowerShell语法及主源码/官网git diff --check通过。
- 当前主程序集加载实际MaterialDesign Dark/BaseStyles/CommonWindow资源，扫码UI23项检查通过，无Checkbox、无确认回调，手机确认进completing，切换/刷新/过期/关窗取消仍正常；默认/账号/最小/过期/200%离屏图已生成，本轮已目视核对默认/最小/过期。宿主.NET11离屏，不冒充客户.NET8整机/DPI验收。
- 此前初始密码UI6项与三态检查通过。用户中心会员信息映射已构建核验，尚未逐一真实会员/过期/长期许可实机视觉验收。
- 浏览器本地官网模块用明显fixture绑定数据验证：绑定行、配置修订冲突、用户列表和已/未绑定筛选5项通过，390px页宽无横向页面溢出，控制台0错误/0警告。桌面/移动截图来自本地源码与mock接口，不是线上后台状态；统计标记样式后续已纠正，未声称所有浏览器截图都是最终版。
- 真实手机授权、支付宝字段回收、VIP真实付款及客户设备尚未执行；生产迁移/Secret/部署已完成。二维码本轮已调整207 DIP；OpenCV从原始图、默认与200%离屏整图解码得到精确官方URL，最小窗口整图未检出二维码，但裁取已知二维码区域后精确解码通过。以上只是fixture编码/离屏可读性检查，不作为真实手机扫码成功声明。
- 本轮CLI浏览器与127.0.0.1临时HTTP已关闭，未新增源码副本/测试工程，PNG只指定visualizations；复用bin/McpVerification。先前LOCALAPPDATA/CanvasVerification/alipay-pages-worker.mjs（1文件620494字节）清理未获执行，继续保留，不改道删除。

## 用户菜单与套餐单源

- 会员按钮悬停修复：RenderAccount 原 UserButton 菜单行模板将悬停 Surface 改为 #F0F1F3，而按钮本地 Foreground=White 优先于模板触发器，形成浅底白字；旧主程序集离屏注入 IsMouseOver 已复现。改为独立 UserMembershipButton（BasedOn AuthButton，自有模板），移除本地背景/前景赋值；默认 #1264E8、悬停 #0F56CC、按下 #0C46A8，白字且不透明，保持36 DIP高/12 DIP横向内边距/8 DIP圆角。键盘焦点显示独立环，禁用态 #DCE4EF/#58677A 覆盖悬停，不继承普通菜单行的浅底逻辑。开通/续费共用，Tag=renew → Request(renew) → 原 MainWindow 会员入口不改，其他菜单样式不改。
- 验证：主工程 dotnet build D:/img/Canvas/ImageColorChanger.csproj --no-restore -p:OutputPath=bin/UserCenterValidation/ 0错误/2条既有WFAC010。当前程序集+实际主题完成42项原生离屏状态检查，两个按钮各验证默认/悬停/按下/焦点/禁用、颜色/不透明度/高度、焦点环、原点击路由与普通菜单行悬停保持；文字对比度分别5.23/6.51/8.55，禁用4.51。状态通过独立控件依赖属性注入，不移动真实应用鼠标；六张200%状态图已核对开通默认/悬停/按下及续费悬停，存指定visualizations。完整主窗口/客户整机DPI与真实会员开通未验，不替换当前运行程序/升版/发布；复用既有验证目录，无新脚本/测试工程/源码副本。后续样式从此入口调整，不回用 UserButton 或本地白字覆盖。

- 当前菜单栏比例：原30 DIP圆头像/36 DIP点击区/未登录12 DIP文字偏小，已调整为40 DIP圆头像/44 DIP点击区/未登录16 DIP文字；登录首字素20 DIP，展开后的账号头字号不连带改变。UserIconButton圆角22适配头像，32 DIP刷新圆背景仍圆形；其余菜单文字21 DIP及按钮32 DIP保持，主菜单自动行高现44 DIP+2 DIP分隔线，不添加固定行高或第二套菜单。
- 比例验证：主工程复用既有bin/UserCenterValidation构建0错误/2条WFAC010。从当前MainWindow.xaml提取原菜单Border，仅移除业务事件并补宿主资源/程序集命名空间，搭载当前UserCenterView完成17项原生检查：1400/1600宽、40/44/16/20 DIP、垂直居中、文字留白、菜单原字号高度、登录退出/空值/中文、登录入口、无箭头/人像、无障碍及刷新尺寸/零边框。整排菜单100%/200%及登录头像离屏已目视核对；不等同完整窗口或客户整机DPI验收，运行中程序未替换。四张有用途菜单图存指定visualizations，未新建脚本/工程/源码副本或输出目录，既有验证输出留在原位置，不归档复制。

- 未登录头像文案已改为完整“用户”：XAML 初始值与 AvatarInitial 回退一致，UpdateSnapshot 同步字号，退出/空用户名不残留旧首字。主工程复用已有 bin/UserCenterValidation 输出构建 0 错误/2 条既有 WFAC010，11 项当前程序集原生控件检查通过，200%离屏已目视核对；未替换当前运行程序、未实测完整主窗口及客户整机 DPI。未升版/安装/发布，无新测试脚本/工程/源码副本；两张文案验收图在指定 visualizations。

- 菜单栏 AccountButton 仅显示字母圆头像，不显示完整用户名、人形图标或下拉箭头；直接点击头像走原 AccountButton_Click → OpenAccount。AvatarInitial 统一从 Snapshot.Username 提取首个 Unicode 字素，菜单栏 AvatarText 和展开后的账号头像共用；未登录或空用户名显示“用户”（顶部16 DIP、账号头14 DIP；登录后的首字素为20/18 DIP）。44 DIP 点击区内为 40 DIP 圆头像，未登录“用户”16 DIP、登录首字素20 DIP；身份切换更新且保留相同快照跳过重建。新增“关于作者”与现有页面共用 Popup，登录/未登录均可进入，返回和 Left 保持原导航。
- OpenAccount 打开且已登录、AlipayBound=null 时发 load_third_party；进入第三方页仍刷新。MainWindow.RefreshUserCenterAlipayAsync 以认证 revision 防重复，同 revision 的忙态与错误进入 Snapshot；20 秒超时、失败保留已知绑定事实，账号变化后迟到结果不覆盖新状态。未知状态不伪装成未绑定，菜单不再显示“待查询”；页面显示查询中/已绑定/未绑定/暂未获取，失败给出重试信息和刷新入口，忙态禁用刷新及绑定/解绑按钮。
- 关于作者：RenderAboutAuthor → 嵌入主程序集的新版 wechat.png → CroppedBitmap(124,402,712,712)，只显示二维码及白色静区，不展示原图昵称/地区。250 DIP 正方形、扫码提示和邮箱 before@yongmu.com.cn；CopyAuthorEmail → Request(copy_author_email) → MainWindow 原统一状态/Clipboard 路径，不直接修改 Snapshot。图片冻结缓存，加载异常只提示邮箱联系，不回退旧资源。后续更换原图需同步核对裁切区域。
- 旧 weixin.png 已从主仓库删除，PackResources 不再收集它；新图作为 WPF Resource 随主程序集分发。原 pay.png、付款图、用户数据及会员页面保持。
- 本轮主源码构建：dotnet build ImageColorChanger.csproj --no-restore -p:OutputPath=bin/UserCenterValidation/，0 错误、2 条既有 WFAC010；默认 bin/Debug 被用户运行进程占用而复制失败，未关闭/替换该进程。当前程序集加载实际 Dark/BaseStyles/CommonWindow 样式完成 20 项原生离屏检查，覆盖用户名隐藏、登录前后入口、绑定四态/失败/忙态/动作路由、新图裁切和邮箱、短空间滚动、PAK 不含旧联系且保留 pay.png；100%/200%图已目视核对。自动查询及认证 revision 保护按当前源码核对；未实测真实登录会话联网查询、微信手机扫码、客户整机 DPI 或替换运行版本。CodeGraph 对新 RefreshUserCenter 未收录，改用 Roslyn 与实际源码，不重复维护索引。验证命令为临时内联执行，未新增测试工程/脚本或源码副本，完成后清理本轮构建输出。

- 未登录账号页头右侧显示蓝色“登录”按钮（34 DIP高，最小64 DIP宽，无障碍名称“登录账号”），直接Request("login")→MainWindow.UserCenter_ActionRequested→OpenUserLogin→原LoginWindow，先收起菜单。已登录显示原32 DIP刷新图标，不显示登录按钮；退出后恢复。未登录即使快照残留旧套餐也显示开通会员，不误显示续费。主源码原生按钮验收含唯一入口、点击路由、键盘焦点/无障碍、相同快照保留树及登录/退出转换；不修改服务端或已安装程序。

- 顶部账号信息右侧刷新改用独立 UserIconButton 模板和 UserAccountRefreshIcon：32×32 DIP 点击区、18 DIP 轻线单向圆箭头，无外框；悬停/按下/键盘焦点仅浅色圆背景，不沿用 UserButton 的焦点方框，也不受全局按钮模板影响。图标 Stroke 绑定按钮 Foreground，忙态透明度 0.4 并禁用；悬停和无障碍名称“刷新账号信息”，Request(refresh) → 原 MainWindow 账号刷新链/revision 防重复保持，不新增菜单行。其他菜单行及更新/第三方图标不连带替换。
- 当前字母头像与刷新重构验证：主工程标准 dotnet build D:/img/Canvas/ImageColorChanger.csproj --no-restore 通过，0 错误/2 条既有 WFAC010；加载当前 bin/Debug 主程序集与实际 Dark/BaseStyles/CommonWindow 样式，23 项控件检查通过（头像单字、无箭头/人像、头像一致、Unicode/空值/登录转换、独立零外框模板、18/32 DIP、键盘/悬停模板、刷新动作/忙态/无障碍）。默认、忙态及 200% 离屏图已目视核对；本轮未运行完整主窗口，也未实测真实账号联网刷新或客户整机 DPI。未升版/安装/提交/发布；没有新测试工程、脚本、源码副本或临时构建目录，五张有用途的控件验收图在指定 visualizations。
- 设备页只显示绑定额度、解绑次数、复制硬件ID与原解绑入口；第三方账号页显示支付宝真实绑定状态、扫码绑定和首次设置密码。load_devices不再查询支付宝，load_third_party单独查询；Left返回和相同快照保留当前页仍生效。
- AuthData.is_vip/registration_trial_days→AuthService.AccountIsVip/RegistrationTrialDays→UserCenterSnapshot；LicenseType/IsVip/RegistrationTrialDays同步进入原AuthStateSnapshot加密持久化，旧缺字段为null待刷新，不从设备额度或剩余期限推断。
- licenses.registration_trial_days只记录以后注册时实际赠送天数；账号密码注册与支付宝自动注册共用原策略，不重新赠送。延期不改原赠送天数；旧许可保持null，不用当前政策回填历史。新增迁移同步替换canvas_alipay_complete写赠送字段及canvas_issue_session返回is_vip，原调用签名/RLS授权不变。
- 官网callback使用fixed backend + redirect=manual（不跟随重定向），Supabase默认域text/plain仅完整固定授权HTML恢复为HTML，CSP/no-store保留。Cloudflare不支持先前redirect=error导致fetch异常，已实际修复；诊断同用manual，已验证配置就绪。旧有效service-role key先私有RPC验证权限，既不信任客户端JWT声明，也不下发任何密钥。
- 主工程标准bin/Debug构建0错误/2既有WFAC010，296后端测试0失败/跳过，五Deno入口通过。原生当前控件26项含菜单拆分、刷新忙态、三种套餐/旧VIP、绑定QR默认/刷新/过期/取消已验证；截图为明显fixture。当前已运行的bin/McpVerification进程是之前构建，不自动关闭用户程序或冒充已换新版。
- 真正客户端解密/响应验签和官方URL验证已通过线上start/status/未授权complete/cancel，尚未手机真实确认、自动注册/实际绑定/重复登录/VIP付款/客户DPI验收。源码中只支持扫码绑定，二维码仍承载官方授权URL，手机端需要确认。

## 解绑与重复绑定约束

- UserCenterView.RenderThirdParty在bound=true时显示“解绑支付宝”→MainWindow.UnbindUserCenterAlipayAsync：查询最新绑定/密码配置→确认→AuthService.UnbindAlipayAsync→加密POST(action=unbind)→canvas_alipay_unbind。_alipayUnbinding阻止重复点击；认证revision/token/取消保护迟到结果，服务端成功后才显示未绑定。
- 数据库provider+APP_ID+subject_type+subject_id唯一，一个软件用户+provider+APP_ID唯一，legacy_user_id另有唯一索引；两个账号抢同一支付宝或一个账号尝试换另一支付宝都返回identity_conflict，保留原记录。真正新旧关系仅来自已验签的双字段，禁止客户端选择目标用户。
- 解绑要求当前有效会话、对应活跃设备/账号及已设置密码；未设密码返回password_required，先从第三方账号设置初始密码。解绑是软件内账号关系停用，不等于撤销支付宝平台所有授权。
- is_bound=false保留原身份归属，原账号可以扫码重新绑定，其他软件账号不占用该身份；扫码登录遇已解绑归属显示账号选择，可输入原账号密码原地重绑；选择创建返回binding_removed，不新建账号或再次赠送试用。
- 解绑与complete统一先APP_ID advisory锁再事务/用户行锁，解绑清空相关待处理/已完成事务结果并置cancelled；旧回调/旧complete返回不重建绑定。不删除用户、密码、许可、设备、session；原账号密码登录保留。
- 官网只查询is_bound=true记录，统计和用户列不把历史保留归属显示成已绑定。管理开关关闭时，已登录用户仍可查询/设置初始密码/解绑，不重新开放扫码登录入口。
- 正确Supabase迁移已安装，canvas-auth-alipay和Pages生产dc809727已部署；线上唯一约束和匿名RPC无执行权限已核对。主程序集真实加密解绑请求用无效会话验证session_expired且零身份写入；真实手机绑定/解绑/重绑尚待操作者验收。
- ContactWindow编译日志是新版XAML+旧code-behind错配：旧WeixinImage/PayImage已换为PaymentImage/ContactImage，当前Window_Loaded/Closed、Refresh_Click、Contact_Expanded、CopyContact_Click、Close_Click均存在。当前磁盘文件已同步，主工程Debug AnyCPU完整Rebuild 0错误/2既有WFAC010；不回滚另一任务的会员界面，不删除用户源码/obj来掩盖错配。若VS仍显示旧代码，重新加载磁盘文件后重建。
- 当前原生36项含解绑按钮路由、ContactWindow事件/控件及菜单/扫码状态检查通过；后端新增唯一/归属/解绑/重复/过期/重放用例，在现有PGlite入口执行，不新建测试工程。回退停用入口并保留is_bound、身份与许可，恢复complete时须配套保留解绑后的归属保护。

最新验证：当前后端全量325项测试通过、0失败/跳过（包括同时维护的其他模块用例），本轮原生36项通过；Debug AnyCPU完整Rebuild 0错误/2既有WFAC010。支付宝双向唯一/保留归属解绑已部署，真实手机绑定解绑重绑尚待验证。

## 扫码后的账号选择（当前实现）

- 已绑定支付宝直接登录；未知身份返回success=true/valid=false/status=needs_account，事务保持authorized，尚不创建用户、会员、设备或会话。旧客户端调用旧complete签名同样受此规则控制。
- LoginWindow扫描区切换为“扫码成功 / 选择要使用的账号”，仅显示“创建账号并登录”和“绑定已有账号”。选择已有账号才展开账号密码，Enter提交、返回收起、近端错误重试；448 DIP紧凑选择态，账密/扫码态608 DIP，不保留大段空白或额外勾选。
- 实际调用：BeginScanAsync → Facade.ScanAlipayAsync四参数重载 → RunAlipayAsync → CompleteAlipayAccountAsync → ChooseScanAccountAsync → AlipayAccountChoice → 加密POST complete。_accountChoice为本轮UI TaskCompletionSource，不保存身份或密码；切换/关闭/到期取消，提交后清空PasswordBox和短期choice.Password。旧三参数签名保留，不暗中选择创建。
- 绑定已有账号：canvas_alipay_link_prepare首先核对id/client_hash、authorized/到期/用途；同一扫码最多5次、同一软件用户跨别名/事务5分钟最多5次，计数表RLS且匿名无权限。服务端verifyPasswordWithLegacy验证原密码，不信任客户端user_id；只把服务器读取的user_id/password_hash快照交给canvas_alipay_resolve。
- canvas_alipay_resolve复核密码快照、账号启用/锁定、身份归属与唯一约束，再复用canvas_issue_session和canvas_alipay_complete_core。在子事务内完成会话/设备/绑定；过期、设备额度、桥接冲突等后续失败会回滚本次新增会话/绑定。成功保存原user_id、原密码与原许可，无重新赠送；已完成重试返回同一有效缓存结果。
- 已解绑身份仅原用户凭密码重绑；另一个软件用户占用该身份或目标账号已有另一身份时返回identity_conflict。已自动创建且拥有会员/数据的账号不自动迁移或删除；账号合并、账号注销和注销后身份释放仍待实现。软件解绑、账号注销、支付宝“授权管理”撤权是不同操作。
- 云端：正确yongmu项目已安装20270102233000迁移并重新部署canvas-auth-alipay；使用独立迁移编号，避免与并行会员素材20270102230000冲突。原33用户/33许可、0活跃绑定不变，不覆盖会员模块。官网callback仍为既有固定转发路由，本轮未重新部署Pages。
- 最新验证：后端全量343项通过，0失败/跳过（显式加载已有PGlite）；支付宝专项113项通过；Deno alipay入口检查通过；当前主工程bin/McpVerification构建0错误/2既有WFAC010。实际WPF主题fixture20项通过，已目视检查紧凑选择、账密和密码错误态；宿主.NET11离屏不代替客户.NET8/DPI验收。
- 线上使用本次主程序集的ClientDeliveryExchange验证加密start/status/未授权complete/未授权existing/cancel；裸官网callback返回受控HTTP400 HTML，匿名resolve无权限。仅创建并取消合成登录事务，未授权任何真实身份、未写账号/许可或客户登录状态。真实手机扫码、四条业务路径、OpenID灰度仍待操作者操作确认。
- 回退：先关闭支付宝登录业务开关，保留账号密码登录、历史归属及本次增量schema；恢复后端时成套核对resolve/core/旧complete包装，不直接恢复未知身份自动注册。当前源码已构建，未升版、安装、提交、推送或替换用户正在运行的程序。

自定义VIP显示：AuthService.AccountIsVip/AccountLicenseType/RemainingDays/ExpiresAt → MainWindow.RefreshUserCenter → UserCenterSnapshot → UserCenterView.RenderAccount。trial+IsVip=true仍显示“VIP 会员”，副标题优先显示“剩余 N 天”，下一行保留真实日期“yyyy.MM.dd 到期”；没有到期日的有效VIP显示“长期有效”，失效保持“已到期”。trial且非VIP仍显示免费试用/剩余天数；小团队和大团队名称不变。仅调整客户端显示分支，不修改数据库、许可类型、到期日、设备额度或续费动作，不根据设备数猜套餐。当前主源码bin/McpVerification构建0错误/2既有WFAC010，原生WPF主题fixture24项通过并已目视核对，截图为示例数据；实际运行旧程序未替换，未升版或发布。后续入口为UI/Controls/UserCenterView.xaml.cs的RenderAccount。
会员剩余天数与日期：UserCenterView.RenderAccount对已登录且有效的有限期套餐优先显示13 DIP中等字重“剩余 N 天”，其下12 DIP次级文字“yyyy.MM.dd 到期”，小团队/大团队/自定义VIP/免费试用共用此显示规则，不把两条信息挤在一行导致截断。天数来自AuthService.RemainingDays（既有GetEffectiveRemainingDays估算服务器时间并向上取整）→MainWindow.RefreshUserCenter→UserCenterSnapshot.RemainingDays；控件只防负值，不另算系统日期。有效且0天显示“今日到期”，无到期日的VIP仍“长期有效”、失效仍“已到期”并保留日期，未登录隐藏残留日期。赠送天数仍放悬停，不改许可、设备或续费动作。当前主工程bin/McpVerification构建0错误/2既有WFAC010，WPF主题fixture24项覆盖300/1/0天、试用、长期、过期、未登录、各套餐与文本宽度；当前离屏正常/试用图已目视核对，真实客户DPI/运行程序仍未替换。无后端改动或部署，无升版、安装、提交和发布。下次入口仍RenderAccount。
## 手机回调与电脑等待反馈（已实现并部署）

- 手机GET固定callback → onRequestGet同步启动processCallback → 固定yongmu/canvas-auth-alipay GET → 原claim/exchange/RSA2/authorized；ReadableStream首块callbackWaitingShell显示等待，后块callbackResultSection由服务端输出结果。Worker ctx.waitUntil保留后台处理，关闭手机页不取消proof。不再依赖手机WebView fetch、Origin或第二次POST。手机脚本只清查询串/计秒/8秒后较慢提示，禁用脚本仍能处理身份和显示最终结果；服务端25秒超时返回结果待确认，不假判身份失败。
- 首屏HTML不嵌入或回显auth_code/state；脚本仅history.replaceState清查询串和计时。流末输出固定状态/文案与隐藏等待区CSS，不转发上游HTML、token、用户字段或错误详情。同源Origin+JSON+4096字节+参数类型/长度/APP检查；固定Supabase项目和callback路由，不接收任意目标。CSP仅nonce脚本/self连接，no-store/no-transform/no-referrer保持，错误请求受控400；主入口每次GET仅一次服务端fetch，无自动重放一次性code；原POST仅兼容已经打开的旧页，不参与新页面。禁用脚本不影响身份处理，静态HTML最终结果仍可见。支付宝App自己的加载/离站提醒和网站收到请求前的网络耗时仍由手机/平台控制。
- 部署采用独立Cloudflare Worker canvas-alipay-callback，只匹配wx.019890311.xyz/api/auth/alipay/callback*，包装入口scripts/alipay-callback-worker.mjs严格只接受准确路径。配置scripts/alipay-callback-worker.toml，代码从主官网源导入，无业务源码副本，不发布其他聊天的会员/支付/官网改动。路由ID fc490191eb0c4e39b8a3a312612d6828，019890311.xyz zone b012b056f18e02bb9b8791e034ebfe02；wx CNAME仍为auth-cf.pages.dev，仅由DNS-only改为proxied=true以让Worker路由生效。Worker observability关闭，日志仅阶段/状态/type不记录回调URL参数；原Pages站点保持。
- 以后单独部署：在D:/img/cloudflare/cf-admin执行npx --yes wrangler@3.114.17 deploy --config scripts/alipay-callback-worker.toml。完整deploy-alipay-login.ps1同步此入口；先核对wx代理状态，callback裸请求检查400/授权参数不完整。未改变RSA2、回调地址、会员、绑定归属或OpenID设置；平台现已启用openid、后端require_openid=true，原ijingdeng已迁移且旧标识绑定0条（此前真人扫码确认）。
- 电脑RunAlipayAsync沿用2秒查询status；pending只条件提示“若手机已确认”，exchanging才报告verifying，authorized/completed才报告completing。status短暂HTTP/请求超时最多连续重试3次，报告reconnecting；总体5分钟及失败/取消规则不变，不重复complete或provider code。
- LoginWindow/AlipayAuthWindow每轮AlipayWaitFeedback持有DispatcherTimer和Stopwatch，1秒更新阶段等待时间；加载、确认身份、完成、重连显示不定进度条。重复相同stage不重置计时；超过8秒明确较慢但仍处理中。账号选择choosing暂停计时，提交completing恢复并显示在选择页/账号表单；失败、刷新、关窗和迟到attempt清理进度/计时器。原二维码刷新与身份/许可校验保留，UI不猜扫码事件或百分比。真实调用：Progress<string> → AlipayWaitFeedback.Report/Render → UI标题/详情/ProgressBar；MainWindow入口与账号状态单源不改。
- 验证：主工程bin/McpVerification构建0错误/2既有WFAC010，当前WPF主题fixture28项覆盖等待/确认/9秒慢响应/完成/重连/选择暂停恢复/刷新取消/绑定窗口；回调专项覆盖首块立即可读/单次服务端处理、无脚本结果、手机断开waitUntil、传输不确定与真实失败区分、POST兼容、CSP和计时清理；全量373项通过0失败/跳过。390×844 Chrome本地演示无横向溢出/0控制台错误，已看到等待页和完成页；明显fixture不作为真人授权验收。
- 线上原域callback GET有效形状合成参数返回200等待HTML/nonce且不回显code，POST无效合成事务返回200 JSON success=false，裸callback400；官网首页200。仅使用合成无效code/state，不读取/重放客户auth_code。新手机真人扫码、不同支付宝WebView/网络、客户.NET8/DPI和桌面安装仍待操作者确认；正在运行的旧程序未替换。
- 回退：停用/移除上述独立Worker路由即可返回既有Pages callback，不删除账号/许可/identity或重置openid；wx代理需回到原DNS-only时保持同CNAME目标。不要回退到复制项目、删密钥或恢复手机号采集。该回退恢复旧等待体验，不称其为新功能已上线。
回调兼容修复证据：上一版移动端fetch/POST依赖导致操作者截图只显示“连接较慢”，最近真实事务pending且exchange_started_at为空；不把原因猜成RSA/OpenID/会员错误。当前已撤掉该依赖，2027-01-02T07:59:18Z更新原canvas-alipay-callback，不改变route、DNS代理、Supabase密钥或账号数据。使用新合成事务（callback-server-flow-verification）的完整线上测试：真实客户端加密start → 不运行浏览器脚本的callback GET → 流首等待/流末结果 → 加密status；exchange_started_at已存在，status为failed且已取消，因为提交了故意无效code，这是换码路径到达的预期结果，不冒充真人登录。线上HTTP200包含waiting/result，client_fetch=false、unknown=false；未读取/重放客户auth_code，用户/会员/设备未变。373全量测试通过，当前未修改C#不另行编译。当前手机旧页面需退出，电脑刷新新二维码重新确认；真人新扫码成功仍待操作者确认。源入口functions/api/auth/alipay/callback.js的onRequestGet/processCallback、functions/_utils/alipay-callback-page.js的callbackWaitingShell/callbackResultSection及scripts/alipay-callback-worker.mjs的ctx.waitUntil。临时bundled worker完成部署后清理，正式源和toml保留，无新源码副本。
