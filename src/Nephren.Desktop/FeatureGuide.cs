using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Nephren.Desktop;

internal sealed record FeatureArticle(string Id, string Category, string Title, string Purpose, string Entry,
    string[] Steps, string Example);
internal sealed record FeatureCategory(string Id, string Title);

internal static class FeatureGuide
{
    internal static readonly FeatureCategory[] Categories = [new("all", "全部功能"), new("blueprint", "城堡蓝图"), new("behavior", "属性与行为"), new("workspace", "作品、媒体与恢复")];
    internal static readonly FeatureArticle[] Articles = [
        new("arrays", "blueprint", "阵列复制与连续放置", "一次生成整排或多排重复布局，或逐个放置同一副本。", "选区内右键 → 阵列复制；粘贴预览中右键 → 连续放置副本。",
            ["选中建筑、墙格和标记，右键打开阵列复制。", "输入行列数和横纵间距。行列数包含原选区，间距按选区起点计算；正数向右、向下。", "检查画布中的全部副本，点击应用阵列。Ctrl+Z 撤销整批。", "逐个指定落点时，Ctrl+C、Ctrl+V，在粘贴预览中右键启用“连续放置副本”。单击或 Enter 放下一份，随后继续选择下一处落点。", "按 Esc 结束连续放置，保留已放好的副本；结束后每次 Ctrl+Z 撤销一份。", "绘制工具下右键退出建造；粘贴、变换和排序预览中右键打开对应操作菜单。"], "选中一座塔，设置 3 列、2 行、横纵间距各 12 格，保留原塔并新增 5 座塔。"),
        new("groups", "blueprint", "命名对象组", "把多座建筑、墙组和标记命名为可整体选取的布局。", "选区内右键 → 对象组；画布右键 → 管理对象组与参考线。",
            ["选择完整步骤与标记，右键对象组 → 将所选对象编组。", "组内对象上右键选择整组，之后可整体移动、复制、变换或锁定。", "在管理窗口中选择、改名、解散或解锁对象组；解散保留所有成员。", "复制、片段及阵列携带完整选中的对象组，新副本形成独立组。保存蓝图时同时保存分组资料。", "局部墙格先拆分为独立步骤，再编组。"], "把城门、两座塔及驻军点编为“东门”，随时选择整组并调整位置。"),
        new("guides", "blueprint", "参考线、对称轴与吸附", "按参考坐标对齐布局，并把放置位置吸附到附近边缘或中心。", "画布右键 → 管理对象组与参考线；显示设置 → 参考线与吸附。",
            ["在管理窗口选择水平或垂直方向，输入坐标后添加参考线；勾选对称轴可用金色轴线标记中心。", "开启吸附，可同时吸附参考线及现有建筑的边缘和中心。", "移动、绘制建筑或粘贴时查看吸附指示线；按住 Ctrl 临时自由放置。", "完整选区内右键 → 围绕对称轴镜像，选择轴后检查预览，Enter 应用。", "参考线随蓝图保存，显示及吸附开关随编辑偏好保存。"], "添加 X=50 的垂直对称轴，将左侧布局镜像到右侧，再用水平参考线对齐塔楼。"),
        new("tool-palettes", "blueprint", "工具栏浮动与吸附", "把常用工具分类放到画布旁边，按自己的操作习惯布置工具栏。", "拖动绘图工具中的分类标题；右键分类标题可直接选择位置。",
            ["按住分类标题上的拖动柄，将工具栏拖到画布中间后松开，成为浮动面板。", "拖到画布左边缘或右边缘，看到吸附预览后松开；多个工具栏可放在同一侧并滚动查看。", "浮动面板底边上下拖动调整高度，右下角调整宽度和高度；减号收起，回转箭头放回工具列表，也可直接拖回左侧工具列表。", "搜索、常用和最近筛选同时作用于所有工具栏；当前绘图工具在各面板间保持同步。", "拖动中按 Esc 取消。右键顶部“绘图工具”按钮可恢复默认布局。布局会随编辑偏好保存，在主窗口和独立窗口之间保留。"], "把“城堡”吸附到右侧，把“墙体与地面”浮动在左上角，绘图时直接切换工具。"),
        new("commands", "blueprint", "命令搜索与自定义快捷键", "按名称查找当前可用操作，为常用工具设置顺手的按键。", "画布右键 → 搜索蓝图命令；默认 Ctrl+Shift+P。",
            ["在画布空闲时打开命令搜索，输入操作或建筑名称。", "选择结果后按 Enter 执行。选区内打开会包含选区操作。", "点击快捷键设置，选择操作，在按键框按下新组合，点击绑定此键，再保存。", "重复键位会显示对应冲突操作；可取消绑定，或恢复单项和全部默认。", "底部快捷键入口与 Shift+F1 展示当前生效键位。"], "为高墙工具绑定 Ctrl+Alt+W，以后直接按键切换工具；文本输入框继续用于文字编辑。"),
        new("blueprint-comparison", "blueprint", "蓝图修改前后对照", "定位最近保存之后的建筑、墙组和施工顺序变化。", "对象属性 → 与已保存版本对照。",
            ["首次保存蓝图后，开启“与已保存版本对照”。", "选择新增、删除、移动、施工顺序、墙组或其他设置筛选。", "点击改动记录定位：红虚线显示原位置，实线显示新位置，移动用连线标记。", "保存后以新保存版本继续对照，撤销和重做同步更新列表。"], "插入一步只显示新增对象；墙组拆分显示墙组变化，方便检查整理结果。"),
        new("selection", "blueprint", "选择范围与重叠对象", "从建筑、墙体和驻军标记中选出真正需要编辑的对象。", "绘图工具上方的选择范围；画布重叠处右键 → 选择此处对象。",
            ["使用“选择”工具，切换全部、建筑、墙与地面或驻军与器械。", "单击选择对象；Ctrl+单击增减选择；Shift+左键拖动框选，Ctrl+Shift+拖动追加。", "重叠处右键选择“选择此处对象”，在列表中预览后选择目标。", "合并墙组默认按完整步骤选择；开启“局部墙格”后按格子选择。"],
            "塔楼上有驻军时，切换“建筑”可以选择塔楼；切换“驻军与器械”可以选择标记。"),
        new("locks", "blueprint", "布局锁定", "避免参考建筑和墙体在编辑时被移动或删除。", "选中对象内右键 → 布局锁定；画布空白处右键可按类别锁定或全部解锁。",
            ["选择要保护的对象，在右键“布局锁定”中选择“锁定所选”。", "锁定后仍可右键命中对象，选择“解锁所选”。", "施工顺序和暂停可继续调整；关闭作品后清除布局锁定。"],
            "先锁定主堡，再整理周围的建筑，可以避免误拖主堡。"),
        new("local-walls", "blueprint", "墙组拆分与局部编辑", "只修改合并墙组中的一段，保留其余墙格。", "选择工具 → 勾选“局部墙格” → Shift+拖动；在高亮墙格内右键 → 布局与局部编辑。",
            ["选择范围建议设为“墙与地面”，勾选“局部墙格”。", "Shift+左键拖动框选需要的格子；Ctrl+Shift+拖动追加。", "直接拖动选区可移动，Delete 可删除，Ctrl+C 只复制所选格子。", "需要单独的施工步骤时，右键选择“将局部格子拆分为独立步骤…”。", "移动、删除和拆分先预览，Enter 应用、Esc 取消，Ctrl+Z 撤销。", "时间轴按完整步骤选择。高墙、矮墙、垛口、护城河和沥青支持局部墙格。"],
            "20 格墙选择中间 4 格拆分，得到剩余 16 格与所选 4 格两个步骤。"),
        new("merge", "blueprint", "局部墙体快捷合并", "把多个同类墙体或地面施工步骤合为一步，减少重复施工记录。", "画布或时间轴选中多个同类墙体步骤后右键 → 快捷合并。",
            ["选择至少两个包含同类墙格的施工步骤；只处理一片区域时，先 Shift 框选该区域。", "右键打开“快捷合并”，检查同类分组、步骤范围和暂停限制。", "局部操作保留“仅合并当前选中的步骤”或“仅合并框选内的格子”；多块区域可分别合并。", "查看结果预览后确认；Ctrl+Z 可撤销整次合并。"],
            "框选东侧城墙并限制在框选格子内合并，西侧城墙仍保留原来的施工记录。"),
        new("layout", "blueprint", "对齐与等距排列", "调整建筑的空间布局，让边缘整齐或间隔均匀。", "关闭“局部墙格”，在画布选择完整对象 → 选区内右键 → 布局与局部编辑。",
            ["用 Ctrl+单击选择至少两个完整建筑步骤或墙组。", "选择左、右、顶端、底端或居中对齐；等距排列需要至少三个对象。", "检查预览中的重叠、越界和连接冲突，Enter 应用、Esc 取消。", "按实体占地外框排列；等距尽量均分边缘间距。"],
            "三座塔之间距离不均匀时，水平等距固定左右两端，只移动中间的塔。"),
        new("measurement", "blueprint", "临时测量与选区尺寸", "查看两个位置的格距，或检查选区占地宽度和高度。", "选择工具下 Alt+左键拖动；对象属性中查看选区尺寸。",
            ["按住 Alt，用鼠标左键从起点拖到终点。", "拖动期间查看横向差、纵向差和直线格距，松开结束。", "选区宽高按对象的实体占地计算。"],
            "横向差 3 格、纵向差 4 格，显示直线距离 5 格。"),
        new("insertion", "blueprint", "新内容插入位置", "决定新绘制或粘贴的内容何时施工。", "对象属性 → 新内容插入位置；画布空白处右键也可设置。",
            ["选择“当前步之后”，新内容插在当前施工锚点之后。", "选择“序列末尾”，新内容追加到整份蓝图末尾。", "开始绘制、粘贴或插入片段前，检查属性中的插入位置摘要。", "关闭“预览跟随选择”后，根据插入位置摘要确定新内容的施工位置。"],
            "要在建塔之前补一段城墙，可先选中前面的步骤，再使用“当前步之后”绘制。"),
        new("ordering", "blueprint", "点选目标调整施工顺序", "把已有步骤快速插入另一个步骤之前或之后，保留选区内部的顺序。", "选中源步骤后 Ctrl+M，或右键 → 施工顺序 → 点选目标调整顺序。",
            ["在画布或时间轴选择要移动的完整施工步骤。", "按 Ctrl+M 固定源选区。", "在画布或时间轴点击目标，插入目标之后；Shift+单击插到之前。", "有有效目标预览时也可按 Enter 确认；Esc 取消。", "局部墙格先拆分为完整步骤，再调整施工顺序。"],
            "选中三座塔的建造步骤，把它们整体移到外墙完成之后。"),
        new("transform", "blueprint", "复制、旋转与镜像", "复用布局，并在提交前调整方向和位置。", "画布选区内右键；Ctrl+C、Ctrl+V。",
            ["选择完整对象或局部墙格，Ctrl+C 复制。", "Ctrl+V 开始粘贴预览；移动鼠标调整位置。", "完整选区可右键选择旋转或镜像；放置预览中也可变换。", "Enter 确认、Esc 取消。", "旋转局部墙格前，先将其拆分为完整步骤。"],
            "复制一侧城门防御布局，镜像后放到城堡另一侧。"),
        new("fragments", "blueprint", "片段库与跨蓝图复用", "把常用防御布局存成可复用的小模板。", "选区内右键 → 保存为片段；蓝图顶部“片段库”。",
            ["选中需要保留的步骤、局部墙格和标记，右键保存为片段并命名。", "在其他蓝图打开片段库，选择片段并插入。", "检查插入位置与画布预览，Enter 确认。", "在片段库中可导入、导出片段文件用于分享。"],
            "把一组塔楼、城墙和驻军点保存为“角楼”，在多份蓝图中复用。"),
        new("stages", "blueprint", "施工阶段与书签", "将长时间轴分成有名字的区间，并记住需要快速返回的位置。", "时间轴右键 → 施工阶段与书签；右侧“阶段”页。",
            ["选择连续的完整步骤，右键将所选区间设为阶段。", "在“阶段”页双击阶段跳到阶段末，右键可筛选、改名或移除阶段划分。", "为单个步骤添加书签；双击书签跳转并定位。", "结束筛选时，在阶段操作中选择“显示全部施工步骤”。", "阶段区间按连续步骤划分；书签随原步骤重排。"],
            "第 1–40 步命名为“基础”，第 41–80 步命名为“外墙”；为关键城门步骤添加书签。"),
        new("playback", "blueprint", "施工播放与暂停", "检查蓝图按施工顺序逐步出现的效果。", "时间轴播放按钮或画布 P；右键播放按钮设置速度。",
            ["按 P 或点击播放，按设定速度逐步预览。", "右键播放按钮可选择速度、暂停点跳转和播放方式。", "默认遇暂停点停止，再次播放从下一步继续。", "多选时间轴步骤后右键，可批量设置或取消施工暂停。", "施工暂停共用对象属性中的全局暂停时长。"],
            "审阅外墙闭合前是否过早建造了内部建筑。"),
        new("statistics", "blueprint", "蓝图统计与资源预算", "查看建造数量、人口容量与各材料费用。", "右侧属性面板 → 统计。",
            ["选择整份蓝图、当前施工进度、当前选区或施工阶段。", "查看步骤数、建筑次数、墙地格数、人口容量和材料合计。主堡提供 10 人容量，每座民居提供 8 人；同位置民居不重复计容量。", "选区和阶段只显示范围内建筑的容量；实际人口由对局决定。", "打开“成本明细”，按资源查看数量、计价单位、单价和小计；双击项目定位。"],
            "主堡加两座民居可容纳 26 人。20 格墙拆分为两步后，数量和材料合计保持一致。"),
        new("display", "blueprint", "施工步号、图层与悬浮提示", "按当前任务调整画布信息密度。", "右侧“显示设置”页。",
            ["按需显示网格、占地及预留格、建筑名称、施工步号和后续步骤。", "调整驻军与器械图标大小，以及悬浮提示的放大倍率。", "将鼠标移到对象上，读取名称、类型和所属施工步号。"],
            "检查建造顺序时开启步号；整理密集驻军点时缩小标记图标。"),
        new("images", "blueprint", "蓝图与阶段图片导出", "生成用于分享、说明或施工对比的 PNG 图片。", "蓝图顶部“导出预览图”或 Ctrl+Shift+E；阶段页 → 阶段与书签 → 导出全部阶段预览图。",
            ["普通导出选择完整蓝图或当前画面，并设置输出大小。", "导出沿用画布图层设置，可先调整名称、步号和标记显示。", "阶段图片先创建阶段，再导出阶段序列到一个新目录。", "阶段末图片累计显示到阶段末；阶段统计计算该阶段区间。"],
            "分别导出“基础完成”“外墙完成”“塔楼完成”的阶段图。"),
        new("behavior-presets", "behavior", "行为预设", "保存常用的一组行为参数，在其他行为中复用。", "属性与行为顶部 → 行为预设…；领主库右键 → 行为预设与批量应用…。",
            ["打开需要复用的行为，完成当前参数输入，再点击“行为预设…”。", "点击“从当前行为创建…”，输入名称，切换分类并勾选要保存的参数。可用“选中此分类”批选，也可跨分类组合参数。", "点击“保存预设”。选择已有预设后，对照“当前值”和“预设值”，勾选本次要应用的参数。", "点击“应用所选参数”，修改进入当前作品。关闭预设窗口后，Ctrl+Z 可一次撤销本次应用；“保存全部”写回作品。", "预设列表右键可改名、导出或删除；“导入预设…”读取分享的 .nephren-behavior 文件。", "复用范围由参数勾选决定，数组参数保留槽位顺序。点击“批量应用…”可把本次勾选的参数应用到其他领主。"],
            "把金币储备和农场上限保存为“经济开局”。应用到另一份行为时，仅勾选金币储备，即可单独复用这一项。"),
        new("behavior-batch", "behavior", "跨领主批量应用与恢复", "把选好的预设参数一次应用到多份行为文件，并保留批量备份。", "行为预设窗口 → 批量应用…；恢复既有记录：行为预设窗口 → 批量记录…。",
            ["选择预设，勾选本次要复用的参数，点击“批量应用…”。", "按领主名和行为文件名勾选目标。同一领主的多份行为可分别选择；当前正在编辑的领主在行为页直接应用预设。", "点击“预览所选文件”，逐项查看文件、参数、当前值和应用值。更改目标后重新预览。", "点击“应用所示更改”，写入所选行为文件，同时保存批量备份。", "撤销批量应用时，打开“批量记录…”，选择记录，点击“预览撤销所选批量记录”，核对后点击“应用所示更改”。", "批量恢复还原记录中各行为文件的完整原版本。同一文件连续应用多次时，按最近到较早的记录逐次恢复。", "恢复记录涉及当前作品时，先关闭或切换该作品，再进入批量记录恢复。"],
            "选择三位领主各自的一份行为，把基础金币储备统一设为预设值。需要回退时，在批量记录中恢复这三份原文件。"),
        new("comparison", "behavior", "行为比较与差异筛选", "查找当前行为与另一份配置之间的差异。", "属性与行为 → 比较文件；搜索栏的“仅差异”。",
            ["选择用于比较的行为文件。", "切换“仅差异”，按分类检查变化字段。", "搜索中文、英文或字段名，定位需要调整的参数。"],
            "将自己的配置与原版领主比较，检查经济和招募策略改动。"),
        new("media", "workspace", "语音、字幕与表情视频", "为自定义领主配置语音事件、字幕和表情视频。", "总览 → 语音与字幕，或属性与行为 → 语音与媒体。",
            ["按语音事件选择文件，或使用批量导入。", "试听并填写对应字幕，按需绑定表情视频。", "完成后点击“保存全部”，统一写入作品。", "PCM WAV 直接导入，其他音频格式通过 FFmpeg 转换。"],
            "为“挑衅玩家 1”设置语音和字幕，并配套相应表情视频。"),
        new("workspace", "workspace", "文件副本、作品与部署", "区分编辑一份文件、复制完整作品和输出到游戏。", "总览的“行为与城堡”“作品管理”；顶部“部署到游戏”。",
            ["文件右键复制或另存副本，生成单份行为或蓝图副本。", "需要完整领主副本时，使用“克隆当前作品”。", "分享整份作品可导出领主 ZIP；部署前先保存并检查。"],
            "只想尝试另一套城堡布局时复制蓝图；想保留媒体并另做一位领主时克隆作品。"),
        new("recovery", "workspace", "草稿、历史与作品备份恢复", "找回未保存编辑、已保存的旧版本或已删除的领主。", "底栏或设置中的“恢复中心”。",
            ["在工作区与备份中选记录恢复，或先备份需要保留的记录。", "在历史版本中选择一份作品恢复为新作品；已有作品打开时也可恢复选中的单个文件。", "在已删除领主中输入新名称恢复。", "外部作品备份先选择 .nephren-backup 文件，查看内容后恢复。"],
            "当前蓝图改坏后，从历史版本恢复一个蓝图文件；需要完整对照时恢复为新作品。"),
        new("configuration", "workspace", "配置备份与恢复", "迁移或找回软件目录设置和界面偏好。", "底栏“配置备份”或设置中的“配置备份与恢复”。",
            ["选择备份，查看时间、版本和配置详情。", "导出配置文件可另行保存；恢复选中的配置后重启生效。", "换电脑后，在设置中调整游戏和作品目录。", "恢复配置后重启生效；行为、蓝图和媒体通过作品备份迁移。"],
            "重装软件后恢复窗口偏好、领主顺序和素材绑定设置。"),
        new("updates", "workspace", "软件更新与候选版", "从 GitHub 发布中检查并安装新版。", "底栏“软件更新”。",
            ["检查当前版本与更新范围，决定是否包含候选版。", "点击检查更新，阅读目标版本说明。", "下载并更新，按窗口提示完成安装和重启；也可打开下载页面取得完整 ZIP。"],
            "希望参与新功能测试时包含候选版，只使用正式版本时关闭该选项。")
    ];

    internal static IEnumerable<FeatureArticle> Query(string category, string search)
    {
        string[] words = search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return Articles.Where(article => (category == "all" || article.Category == category) &&
            words.All(word => $"{article.Title} {article.Purpose} {article.Entry} {string.Join(' ', article.Steps)} {article.Example}"
                .Contains(word, StringComparison.OrdinalIgnoreCase)));
    }

    internal static string CategoryFor(string page) => page is "blueprint" or "behavior" ? page : page == "all" ? "all" : "workspace";
    internal static void Show(Window? owner, string page)
    {
        if (OperationWindow.IsBusy) return;
        var dialog = new FeatureGuideWindow(CategoryFor(page));
        if (owner?.IsVisible == true) dialog.Owner = owner;
        dialog.ShowDialog();
    }
    internal static void ShowArticle(Window? owner, string id)
    {
        if (OperationWindow.IsBusy) return;
        var article = Articles.Single(item => item.Id == id);
        var dialog = new FeatureGuideWindow(article.Category);
        dialog.SelectArticle(id);
        if (owner?.IsVisible == true) dialog.Owner = owner;
        dialog.ShowDialog();
    }
    internal static void AttachHelp(Window window, Button accept, string id, string page)
    {
        var help = new Button { Content = "功能说明", Margin = new Thickness(0, 0, 8, 0), ToolTip = "查看本功能的入口、操作步骤与示例（F1）", Style = (Style)Application.Current.FindResource("QuietButton") };
        help.Click += (_, _) => ShowArticle(window, id);
        ((Panel)accept.Parent).Children.Insert(0, help);
        window.PreviewKeyDown += (_, e) => { if (e.Key == Key.F1 && Keyboard.Modifiers == ModifierKeys.None) { e.Handled = true; ShowArticle(window, id); } };
        ShortcutReference.BindHelp(window, page);
    }
}

internal sealed class FeatureGuideView : UserControl
{
    private readonly ComboBox category;
    private readonly TextBox search;
    private readonly ListBox topics;
    private readonly StackPanel article = new();
    private readonly ScrollViewer scroll;
    private readonly TextBlock count = new();

    internal FeatureGuideView(string initialCategory = "all")
    {
        var layout = new Grid(); Content = layout;
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto }); layout.RowDefinitions.Add(new()); layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var filters = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        filters.RowDefinitions.Add(new() { Height = GridLength.Auto }); filters.RowDefinitions.Add(new() { Height = GridLength.Auto });
        filters.ColumnDefinitions.Add(new() { Width = new GridLength(190) }); filters.ColumnDefinitions.Add(new());
        filters.Children.Add(new TextBlock { Text = "功能分类", Margin = new Thickness(0, 0, 0, 4) });
        var searchLabel = new TextBlock { Text = "搜索功能、用途或操作", Margin = new Thickness(0, 0, 0, 4) }; Grid.SetColumn(searchLabel, 1); filters.Children.Add(searchLabel);
        category = new ComboBox { ItemsSource = FeatureGuide.Categories, DisplayMemberPath = nameof(FeatureCategory.Title),
            SelectedItem = FeatureGuide.Categories.FirstOrDefault(item => item.Id == initialCategory) ?? FeatureGuide.Categories[0], Margin = new Thickness(0, 0, 8, 0), ToolTip = "按功能所属页面筛选说明。" };
        search = new TextBox { Padding = new Thickness(7, 5, 7, 5), ToolTip = "搜索名称、用途、入口或操作步骤；Ctrl+F 聚焦搜索。" };
        foreach (Control control in new Control[] { category, search })
        {
            control.Background = (Brush)FindResource("Raised"); control.Foreground = (Brush)FindResource("Text"); control.BorderBrush = (Brush)FindResource("Border");
        }
        search.CaretBrush = (Brush)FindResource("Accent");
        AutomationProperties.SetName(category, "功能说明分类"); AutomationProperties.SetName(search, "功能说明搜索");
        Grid.SetRow(category, 1); filters.Children.Add(category); Grid.SetRow(search, 1); Grid.SetColumn(search, 1); filters.Children.Add(search); layout.Children.Add(filters);
        var body = new Grid(); body.ColumnDefinitions.Add(new() { Width = new GridLength(210) }); body.ColumnDefinitions.Add(new());
        body.RowDefinitions.Add(new()); body.RowDefinitions.Add(new() { Height = new GridLength(0) });
        Grid.SetRow(body, 1); layout.Children.Add(body);
        topics = new ListBox { Margin = new Thickness(0, 0, 10, 0), Background = (Brush)FindResource("Surface"), BorderThickness = new Thickness(0) };
        ScrollViewer.SetHorizontalScrollBarVisibility(topics, ScrollBarVisibility.Disabled);
        AutomationProperties.SetName(topics, "高级功能目录");
        var label = new FrameworkElementFactory(typeof(TextBlock)); label.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(FeatureArticle.Title)));
        label.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap); topics.ItemTemplate = new DataTemplate { VisualTree = label };
        body.Children.Add(topics);
        scroll = new ScrollViewer { Content = article, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        var detail = new Border { Background = (Brush)FindResource("Surface"), Padding = new Thickness(12), CornerRadius = new CornerRadius(5), Child = scroll };
        Grid.SetColumn(detail, 1); body.Children.Add(detail);
        count.Style = (Style)FindResource("MutedLabel"); count.Margin = new Thickness(0, 8, 0, 0); Grid.SetRow(count, 2); layout.Children.Add(count);
        category.SelectionChanged += (_, _) => Refresh(); search.TextChanged += (_, _) => Refresh(); topics.SelectionChanged += (_, _) => ReadArticle();
        SizeChanged += (_, _) =>
        {
            bool compact = ActualWidth < 660;
            body.ColumnDefinitions[0].Width = compact ? new GridLength(1, GridUnitType.Star) : new GridLength(210);
            body.ColumnDefinitions[1].Width = compact ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            body.RowDefinitions[0].Height = compact ? new GridLength(100) : new GridLength(1, GridUnitType.Star);
            body.RowDefinitions[1].Height = compact ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            topics.Margin = compact ? new Thickness(0, 0, 0, 8) : new Thickness(0, 0, 10, 0);
            Grid.SetColumn(detail, compact ? 0 : 1); Grid.SetRow(detail, compact ? 1 : 0);
        };
        PreviewKeyDown += (_, e) => { if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { search.Focus(); search.SelectAll(); e.Handled = true; } };
        Refresh();
    }

    private void Refresh()
    {
        string? previous = (topics.SelectedItem as FeatureArticle)?.Id;
        var matches = FeatureGuide.Query(((FeatureCategory)category.SelectedItem).Id, search.Text).ToArray();
        topics.ItemsSource = matches; topics.SelectedItem = matches.FirstOrDefault(item => item.Id == previous) ?? matches.FirstOrDefault();
        count.Text = matches.Length == 0 ? "没有匹配的功能，可更改分类或搜索词。" : $"{matches.Length} 项功能 · 选择目录查看详细操作";
        ReadArticle();
    }

    internal void SelectArticle(string id)
    {
        var item = FeatureGuide.Articles.Single(article => article.Id == id);
        search.Clear(); category.SelectedItem = FeatureGuide.Categories.Single(entry => entry.Id == item.Category);
        topics.SelectedItem = topics.Items.OfType<FeatureArticle>().Single(article => article.Id == id);
        topics.ScrollIntoView(topics.SelectedItem);
    }
    private void ReadArticle()
    {
        article.Children.Clear();
        if (topics.SelectedItem is not FeatureArticle item) { AddText("没有匹配的功能", true); return; }
        var title = AddText(item.Title, true); title.FontSize = 20; title.Foreground = (Brush)FindResource("Accent");
        AddText(item.Purpose);
        Section("操作入口", item.Entry);
        AddText("操作步骤", true);
        for (int index = 0; index < item.Steps.Length; index++) AddText($"{index + 1}. {item.Steps[index]}");
        Section("示例", item.Example);
        scroll.ScrollToTop();
    }
    private TextBlock AddText(string text, bool heading = false)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, heading ? 10 : 3, 5, 5),
            FontWeight = heading ? FontWeights.SemiBold : FontWeights.Normal };
        article.Children.Add(block); return block;
    }
    private void Section(string title, string text) { AddText(title, true); AddText(text); }
}

internal sealed class FeatureGuideWindow : EditorDialog
{
    private readonly FeatureGuideView guide;
    internal void SelectArticle(string id) => guide.SelectArticle(id);
    internal FeatureGuideWindow(string category = "all") : base("功能说明", 930)
    {
        SizeToContent = SizeToContent.Manual; ResizeMode = ResizeMode.CanResize;
        Width = Math.Min(930, SystemParameters.WorkArea.Width); Height = Math.Min(740, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(540, Width); MinHeight = Math.Min(480, Height);
        var layout = new Grid(); ((Border)Content).Child = layout; ((Border)Content).Background = (Brush)FindResource("Background");
        layout.RowDefinitions.Add(new() { Height = GridLength.Auto }); layout.RowDefinitions.Add(new()); layout.RowDefinitions.Add(new() { Height = GridLength.Auto });
        layout.Children.Add(new TextBlock { Text = "功能说明", Style = (Style)FindResource("Heading"), Margin = new Thickness(0, 0, 0, 8) });
        guide = new FeatureGuideView(category); Grid.SetRow(guide, 1); layout.Children.Add(guide);
        var close = new Button { Content = "关闭", IsCancel = true, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        close.Click += (_, _) => Close(); Grid.SetRow(close, 2); layout.Children.Add(close);
    }
}
