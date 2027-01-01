---
name: workspace
description: 判断用户要查状态、操作本地媒体或歌词、显示经文、控制投影、播放、字幕与 NDI，还是导入导出项目。
---

# 程序模块操作

## 先区分查询、编辑与现场动作

| 用户说 | 先查什么 | 动作边界 |
|---|---|---|
| “有这首歌的谱吗” | online-scores 的 search_online_scores | 除非指定本地，否则查在线歌谱，不搜普通网页 |
| “找我导入的伴奏”“查歌词库” | list_media_files 或 list_lyrics_songs | 返回候选，不自动播放或改词 |
| “查一段经文”“显示这段经文” | 前者用 read_bible_passage 或 search_bible，后者核对译本和章节后用 show_bible_passage | 查阅不改变画面，显示不等于启动投影 |
| “投影开了吗”“打开投影” | get_projection_state | 前者只报告状态；后者先核对目标屏幕，已开启不重复切换 |
| “暂停一下”“继续” | 根据刚才操作的对象，读取媒体或录制播放状态 | 多个播放源同时活动时只问要控制哪个 |
| “检查字幕”“开始字幕”“检查 NDI” | get_caption_state 或 get_ndi_state | 查询不启动采集或推流；启动时核对用户指定的声音来源 |
| “导出这个项目” | get_transfer_state，定位项目和新文件路径 | 不把未确定的项目解释为导出全部 |

先完成可独立完成的只读部分。模块未勾选时说出缺少的中文模块名和“文件 → MCP → 功能模块”入口，刷新工具列表后再继续。不要为完成一个动作要求开放所有模块。结果说明实际状态、失败原因及尚未完成的步骤。

## 统一顺序

1. 先读 tools/list；常规模块可用时，用 get_capabilities 和 get_module_actions(module) 读取对应操作说明、参数、效果标记与当前权限。
   直接调用返回的tool，不根据截图坐标点击，不猜测未接入按钮。全程序业务模块代码化是目标，当前目录不是全部功能已完成的声明。
2. 读取模块get_*_state；写操作使用刚返回的stateSha256作为expectedStateSha256。当前操作对象变化后重新读取。
   模块状态通常在state字段内。媒体实时进度、NDI连接数量、字幕内容不进入稳定哈希，避免持续变化阻塞操作。
3. 用户明确要求改变画面、播放、采集或设置时，机器参数confirm=true；不把参数确认变成反复向用户询问。
   applied=false或action_incomplete只表示目标尚未达成，核对实际state，不虚报播放、采集、显示或保存成功。
4. 功能许可按模块和动作合并逐次校验。MCP KEY不代替登录账号/许可证，客户端声明也不算授权。
   无登录、未开通、到期、设备或签名异常时按真实提示处理，在程序内登录/刷新后再读取和执行；不通过其他入口绕过。
5. 配置使用原字段与渲染入口；数值/枚举先校验。配置写入不是事务，IO异常时读取最新状态后恢复，勿宣称整批原子。
   操作后再读状态，必要时get_preview_image核对主画面；构建、工具返回、安装和设备验收是不同层次。

## 媒体库与播放

list_media_folders/list_media_files只查询已导入目录和素材，支持query/offset/limit及文件类型；nextOffset非空时继续取页。
folderId省略查询全部，0查询根目录；多目录素材通过原folder_images映射定位。open_media传真实mediaId，
调用文件树打开入口，保留本地编辑、歌词保存、分割编辑与现场锁定保护。先打开视频/音频，再control_media执行
play/pause/stop/previous/next；seek_media位置0–1，set_media_volume音量0–100，set_media_play_mode使用Random/LoopOne/LoopAll。
原播放器异步事件可能稍后更新状态，applied=false时重新读取，不重复跳到另一首。

## 圣经

list_bible_books读取书卷id和章数，read_bible_passage后台读取当前译本经文范围，search_bible支持关键词/拼音和分页。
这些读取不切换画面。show_bible_passage调用原圣经页面与经文加载入口；highlight_bible_verse只操作当前显示的真实verseId。
set_bible_version以availableVersions为准，set_bible_style修改原字体/字号/行高/颜色字段。历史锁定或投影锁定时保持原内容，
不能用读取接口代替已经显示/投影。译本查询期间变化时重新读取。

## 投影

get_projection_state读取实际开关、尺寸、锁定锚点与accountProjectionAllowed。set_projection_enabled显式启停，
原AuthService.CanUseProjection和Manager目标屏幕策略仍生效。有效试用若被原策略允许，仍属于原程序权限，不是AI新增授权。
set_projection_lock只操作当前幻灯片编辑器，额外要求Slides许可；确认解锁可能恢复现场同步，不隐瞒画面影响。
list_projection_screens按原Manager的屏幕列表返回名称、真实主屏标记与物理尺寸；set_projection_screen只在投影停用时更换目标。

## NDI

get_ndi_state读取总开关、通道、音频、水印、Runtime与连接数；读取不启动发送。set_ndi_enabled缺Runtime时不自动安装。
set_ndi_channel控制Slide/Transparent/Watermark；字幕通道用set_caption_ndi，同时要求LiveCaption和Ndi。
list_ndi_audio_devices只枚举设备；set_ndi_audio启用声音前确认采集意图、启用总开关并选择真实设备id。
set_ndi_watermark调整文字/位置/字体/字号/透明度，watermarkPositions列出位置。配置已写入不代表对端收到声音或画面，
set_ndi_auto_start只设置原自动启动偏好，不在当前请求里启用发送。
检查实际运行/错误/连接状态，再由用户验收对端。

## AI面板与字幕

open_ai_panel打开原面板，不自动选传道人、开始解读计费或采集。set_ai_project_context要求AiPanel和Slides，
读取项目并等待用户选择传道人；已有会话时先在面板结束再设置，不把读取主题报成已解读。
get_caption_state读取真实识别/显示/样式；set_caption_enabled按Microphone/SystemLoopback启动或停止原流程，
确认用户要采集声音，缺识别配置如实返回未完成，不自动填KEY。set_caption_style使用原字号10–100、字距0–10、
行间距等级0–10；state.style.lineGap是换算后的实际间距，不直接拿它当等级回传。

## 全界面统一操作

get_function_catalog查询正式程序集全部界面声明，get_ui_actions读取运行中按钮/菜单/参数控件的真实id、值和权限。
invoke_ui_action调用原Command/Click，set_ui_value按类型设置文本/数值/选项/开关，触发原事件及绑定；
不模拟坐标、不反射任意函数、不强制启用控件。get_ui_operation区分排队、已调用原入口和业务完成，
进一步读取业务状态核对；设置、主题、通知、动态菜单和对话框也使用同一适配。详情读取ui-actions技能。

## 歌词、录制播放、分割与包传输

歌词：list_lyrics_songs/get_lyrics_song读取独立歌曲库，不混入图片私有歌词；create/rename/delete_lyrics_song管理库条目，
open_lyrics_song调用原保存/打开入口，set_lyrics_text/set_lyrics_layout/save_lyrics_state/close_lyrics_editor
编辑当前入口，保留其他模式内容。删除/重命名用歌曲哈希，其余用get_lyrics_state哈希；原输入/保存/锁定保护保留。

录制播放：get_transport_state/get_timing_script读取状态；control_transport使用原录制、播放、暂停、合成和关键帧入口，
set_composite_duration使用原保存入口。停止录制保留程序原自动播放行为，不报告不存在的状态。
set_transport_play_count保存播放次数（-1无限），set_composite_speed调整运行中的合成播放速度；
delete_keyframe/clear_keyframes/jump_to_keyframe使用真实当前图片归属与索引。save_timing_script使用get_timing_script哈希，
entriesJson按播放顺序给出keyframeId/duration或原图模式toImageId/duration，保存后回读。编辑脚本及删除关键帧先停止播放录制。

分割：get_split_state读取真实模式/区域，set_split_mode/select_split_region/set_split_media/set_split_display_mode
使用原布局、缓存、图片加载和保存入口，需要Slides+SplitImage；图片必须来自已导入库。
也可用set_split_image_path把明确本地图片路径放入指定regionIndex，clear_split_region只清空指定区域。
set_split_display_mode接受FitCenter/Fill/FitTop，兼容Stretch映射Fill；原入口同时保存后续分割图的全局偏好，
操作后核对页面保存与当前显示，避免把缓存路径当成落盘证明。

HDP包：get_transfer_state读取项目库哈希；import_slide_package提供现有绝对路径，export_slide_package
提供新.hdp绝对路径，projectId=0表示全部。复用原包验证和DTO映射；目标已存在保持原文件，失败核对新增项目，
不把部分导入报成完整完成。原窗口的文件选择流程仍可通过统一界面入口调用，需用户完成原生选择器。

恢复设置使用修改前状态和新哈希；没有跨模块自动撤销历史，不把停止播放/退出投影称为撤销已保存数据。
全界面声明目录和通用适配不是所有设备业务已验收的承诺；账号凭据与自定义鼠标/键盘交互按实际提示处理。

背景视频使用get_slide_video_state/control_slide_video，不操作主媒体播放器；投影刷新用refresh_slide_projection，关闭项目用get_slide_live_state/close_slide_project。saved、requested、applied、实际播放及deviceVerified分别核对；会话变化及许可撤销停止旧操作。
