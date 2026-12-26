# Html5View 鱼缸性能与媒体接入记录

2026-12-26，Windows x64，.NET SDK 11.0.100，Core i7-13620H，Intel UHD，硬件 D3D11，系统缩放 125%。仓库使用 AwAUI 0.3.24 的 NuGet 发布包，对照本机 `D:\AwAUI` 的 `fe7fdf9f`。本次会话中 `E:\AwAUI` 不存在。外部源码和 Jaunt.X 子模块保持原样。

## 2000 条鱼

实站使用 [Toolshu 鱼缸](https://toolshu.com/fishbowl)，ShoneBrowser 窗口 1280×900 DIP，内容区 1280×828 DIP。桌面探针点击开始后调用页面已有的数量设置函数，采样期间检查鱼群长度为 2000。以页面实际绘制计数的增量除以经过时间得到每秒绘制次数。另以宿主 FrameCompleted 统计帧间隔。网页仪表封顶 60，两个计数都不能证明显示器实际呈现了多少帧。

每轮另启进程，设置鱼数后约 3.8 秒开始记录，窗口约 14.5 秒。下表按运行顺序排列，两组交换版本顺序。间隙为相邻宿主帧完成时刻之差减去当前帧工作时间。分配采用每轮记录窗口结束前最后 11 个连续采样间隔，约 8.4 秒，用 UI 线程分配增量除以同期绘制次数，含探针开销。

| 日志目录 | AwAUI | 网页绘制/秒 | 宿主帧/秒 | 平均间隙 ms | 帧间隔 P99 ms | 后段分配 B/次 |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| pair1-new | 0.3.24 | 23.33 | 23.44 | 0.37 | 222.41 | 23,527 |
| pair1-old | 0.2.25 | 22.22 | 22.20 | 13.76 | 75.49 | 198,544 |
| pair2-old | 0.2.25 | 41.23 | 41.51 | 11.62 | 46.94 | 198,614 |
| pair2-new | 0.3.24 | 55.38 | 57.00 | 3.93 | 31.86 | 22,595 |

两组后段分配下降约 88%。第一组新版启动慢，整段分配仍有 190,268 B/次，且尾延迟高于旧版。第二组新版后段为 56.87 次/秒。早期只升级包的隔离测量为 57.86 次/秒。单次结果受运行时预热和系统负载影响，无法据此认定稳定达到 60 FPS。另用同尺寸内容区的 WebView2 159.0.4402.78，预热 5 秒，20.285 秒内绘制 1267 次，约 62.46 次/秒。

旧版连续绘制每轮都要等待 Win32 定时器。新版沿用 AwAUI 的显示器周期和高精度唤醒。Canvas 仅对上一次成功合批、大于等于 85,000 字节、尺寸不变且整幅重画的首段借用两帧存储。提交时交换读写槽，跨帧复制与普通绘制使用快照。避免反复计算矩阵逆、缩放等级、图片身份和空裁剪，按上下文复用文本段落构建器。屏幕绘制继续按原顺序合批，导入纹理失效且设备可用时重建。未改站点脚本、时钟、系统电源配置或优先级。

本机证据在 `artifacts/fish26/<日志目录>/run.log`、`times.log`、`busy.png` 和 `artifacts/fish26-web/trial/frames.log`。四次配对运行均未记录脚本异常。隔离检查 `artifacts/fish26-check/out.log` 覆盖八帧命令存储复用、提交前后可见性、复制、读回和调整画布大小。

## 图片

AwAUI 原有的 BMP、ICO、CUR 解码已接入网页。Sdcb.SimdCodecs 2.1.0 按格式引入 TIFF、JPEG 2000、QOI、PNM 模块，扩展格式单边不超过 4096，网页单图不超过 800 万像素，脚本解码单次不超过 1,048,576 像素。TIFF 读取首页。显示位图直接接收预乘 RGBA，脚本解码阶段使用独立的直通 RGBA 缓冲。

在本机执行 `node artifacts/fish26-images/probe.cjs`。BMP、ICO、CUR、PBM、PGM、PPM、PAM、ASCII PNM、TIFF、QOI、JP2、J2K 共 12 个样本均通过 img、picture、CSS 背景、image-set 和 ImageDecoder 的离线检查。截断、MIME 错配、超限尺寸拒绝。结果见 `artifacts/fish26-images/summary.json`。

## 视频

仅桌面 Demo 引用 SharpH26X 0.5.0，必要依赖为 SharpMP4Common 0.5.0。按 `D:\SharpMP4` 和 NuGet 实际 API 核对。宿主在后台线程有界读取本地响应字节，准备好 AwAUI 临时媒体文件后才通知窗口线程。没有启用环回监听。原生直连沿用显式授权流程，跳过本地探测。

`MovieContainer.Inspect` 最多检查 4096 个容器块，仅提取媒体类型和视频尺寸，对 avc1、hvc1 的序列参数集使用 SharpH26X 检查 NAL 头。可为缺失类型或通用二进制响应识别完整的 MP4、分片 MP4、M4V 和 MOV。独立初始化片段和单独媒体片段不能靠该识别流程直接播放。后续可在 Inspect 内接入完整 SharpMP4 轨道读取，保持播放器、下载许可和生命周期不变。

以本机两个样本作为受限 HTTP 客户端的模拟响应，交给真实 AwAUI 和 Windows Media Foundation 播放。普通 MP4 使用通用二进制类型，分片 MP4 使用 video/x-m4v。首次观察到 AwAUI 0.3.24 的 TryGetNativeVideoSize 优先传出宽高比 16×9。宿主在首次就绪前保留与该比例一致的轨道尺寸。复测两个样本均收到播放和进度事件，尺寸分别为 1280×720、640×360。证据见 `artifacts/fish26-play/run.log`。另用合成的 HEVC 配置头、品牌变更、损坏的 AVC 头和截断输入检查识别逻辑，见 `artifacts/fish26-sharp/headers.log`。

实际解码由系统负责。未验证全部编解码器、真实 MOV 和 HEVC 播放、网络媒体长稳、声画同步、GPU 设备重置、NativeAOT、裁剪和实际屏显延迟。

## 构建和回归

从仓库根目录执行 `dotnet restore Html5View.slnx --locked-mode`、`dotnet build Html5View.slnx -c Release --no-restore` 和 `Verify-G4.cmd`。最终 Release 构建零警告、零错误，G1–G4 预检通过。早期 G2 WebView2 启动曾超时，独立重跑和最终完整链路均通过，保留原超时和验收条件。

| 检查 | 结果与本机证据 |
| --- | --- |
| G1 | `artifacts/g1-27718-5228` 包图与发布物检查通过。SharpH26X 和 SharpMP4Common 只在桌面 Demo，未引入 SharpMP4.dll |
| G2 | `artifacts/g2-9507-5089` 13 组配对快照通过 |
| G3 | `artifacts/g3-24043-1483` 文档与交互预检通过 |
| G4 | `artifacts/g4-15000-16737` 表格、Grid、文档流和嵌套预检通过 |

隔离探针、日志与样本在本机运行，未新增仓库单元测试。
