using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using SessionDock.Core;

namespace SessionDock.Plugin;

/// <summary>
/// 칸 모습을 키 이미지(PNG)로 그린다. 배치와 색은 시안 A(prototype/session-key-design 브랜치의 시안 파일)를 따른다.
/// 크기는 키 한 변에 대한 비율이다. 시안의 CSS 값에서 시작했고, 실제 293S에서 작아 보여서 글자를 키우고 여백을 줄였다.
/// </summary>
internal sealed class KeyRenderer
{
    // Mirabox 기본 플러그인의 키 이미지가 126×126이라 같은 크기로 그린다.
    // 293S가 실제로 받는 크기는 기기에서 확인한다(설계 문서 확인 항목 6).
    public const int Size = 126;

    private const string FontName = "Malgun Gothic";

    private static readonly Color ScreenOff = Color.Black;
    private static readonly Color KeyBackground = ColorTranslator.FromHtml("#121214");
    private static readonly Color KeyBorder = ColorTranslator.FromHtml("#2a2a2f");
    private static readonly Color EmptyBackground = ColorTranslator.FromHtml("#0e0e10");
    private static readonly Color EmptyNumberColor = ColorTranslator.FromHtml("#4a4d53");
    private static readonly Color EmptyLabelColor = ColorTranslator.FromHtml("#3f4147");
    private static readonly Color TitleColor = ColorTranslator.FromHtml("#f1f1f3");
    private static readonly Color UntitledColor = ColorTranslator.FromHtml("#8b8e95");
    private static readonly Color SlotNumberColor = ColorTranslator.FromHtml("#6f7279");
    private static readonly Color ProjectColor = ColorTranslator.FromHtml("#7b7f86");
    private static readonly Color IdleTextColor = ColorTranslator.FromHtml("#8a8d94");
    private static readonly Color Pink = ColorTranslator.FromHtml("#ff4d8d");
    private static readonly Color PinkBackground = ColorTranslator.FromHtml("#3d0f24");
    private static readonly Color Yellow = ColorTranslator.FromHtml("#ffd23f");
    private static readonly Color YellowBackground = ColorTranslator.FromHtml("#3b3000");
    private static readonly Color Green = ColorTranslator.FromHtml("#2bd46a");
    private static readonly Color GreenBackground = ColorTranslator.FromHtml("#0b3b1d");
    private static readonly Color ClaudeBadge = ColorTranslator.FromHtml("#e8794a");
    private static readonly Color CodexBadge = ColorTranslator.FromHtml("#19a974");

    private static readonly float Padding = Scale(0.06);

    /// <param name="lit">
    /// 깜빡이는 상태(작업중, 입력 필요)의 두 장면 중 어느 쪽인지. false면 테두리와 배경이 대기 색으로 돌아가고
    /// 상태 글자 색만 남는다. 깜빡이지 않는 상태에서는 쓰지 않는다.
    /// </param>
    public byte[] Render(SlotView view, bool lit = true)
    {
        using var bitmap = new Bitmap(Size, Size, PixelFormat.Format32bppArgb);
        using (Graphics g = Graphics.FromImage(bitmap))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.Clear(ScreenOff);

            if (view.IsEmpty)
            {
                DrawEmpty(g, view.SlotNumber);
            }
            else
            {
                DrawFrame(g, view.State, lit);
                float topRowBottom = DrawTopRow(g, view);
                DrawTitle(g, view, topRowBottom);
                DrawBottomRow(g, view);
            }
        }

        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private static float Scale(double ratio)
    {
        return (float)(Size * ratio);
    }

    private static void DrawFrame(Graphics g, SessionState state, bool lit)
    {
        Color border;
        Color background;
        switch (lit ? state : SessionState.Idle)
        {
            case SessionState.Working:
                border = Pink;
                background = PinkBackground;
                break;
            case SessionState.NeedsInput:
                border = Yellow;
                background = YellowBackground;
                break;
            case SessionState.Done:
                border = Green;
                background = GreenBackground;
                break;
            default:
                border = KeyBorder;
                background = KeyBackground;
                break;
        }

        float borderWidth = Scale(0.025);
        float inset = borderWidth / 2;
        var rect = new RectangleF(inset, inset, Size - borderWidth, Size - borderWidth);

        using GraphicsPath path = RoundedRectangle(rect, Scale(0.12));
        using var fill = new SolidBrush(background);
        using var pen = new Pen(border, borderWidth);
        g.FillPath(fill, path);
        g.DrawPath(pen, path);
    }

    /// <summary>
    /// 빈 칸: 점선 테두리, 오른쪽 위 칸 번호, 가운데 "빈 칸".
    /// </summary>
    private static void DrawEmpty(Graphics g, int slotNumber)
    {
        float borderWidth = Scale(0.025);
        float inset = borderWidth / 2;
        var rect = new RectangleF(inset, inset, Size - borderWidth, Size - borderWidth);

        using (GraphicsPath path = RoundedRectangle(rect, Scale(0.12)))
        using (var fill = new SolidBrush(EmptyBackground))
        using (var pen = new Pen(KeyBorder, borderWidth) { DashStyle = DashStyle.Dash })
        {
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
        }

        using var numberFont = new Font(FontName, Scale(0.095), FontStyle.Regular, GraphicsUnit.Pixel);
        using var numberBrush = new SolidBrush(EmptyNumberColor);
        using var numberFormat = new StringFormat { Alignment = StringAlignment.Far };
        g.DrawString(slotNumber.ToString(), numberFont, numberBrush, new RectangleF(Padding, Padding, Size - Padding * 2, Size), numberFormat);

        using var labelFont = new Font(FontName, Scale(0.11), FontStyle.Regular, GraphicsUnit.Pixel);
        using var labelBrush = new SolidBrush(EmptyLabelColor);
        using var labelFormat = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString("빈 칸", labelFont, labelBrush, new RectangleF(0, 0, Size, Size), labelFormat);
    }

    /// <summary>
    /// 왼쪽 위 에이전트 배지와 오른쪽 위 칸 번호를 그리고, 그 줄의 아래쪽 y를 돌려준다.
    /// </summary>
    private static float DrawTopRow(Graphics g, SlotView view)
    {
        string badgeText = view.Agent == AgentKind.Claude ? "Claude" : "GPT";
        Color badgeColor = view.Agent == AgentKind.Claude ? ClaudeBadge : CodexBadge;

        using var badgeFont = new Font(FontName, Scale(0.105), FontStyle.Bold, GraphicsUnit.Pixel);
        SizeF textSize = g.MeasureString(badgeText, badgeFont, PointF.Empty, StringFormat.GenericTypographic);
        float badgePadX = Scale(0.045);
        float badgePadY = Scale(0.01);
        var badgeRect = new RectangleF(Padding, Padding, textSize.Width + badgePadX * 2, textSize.Height + badgePadY * 2);

        using (GraphicsPath path = RoundedRectangle(badgeRect, Scale(0.04)))
        using (var badgeBrush = new SolidBrush(badgeColor))
        {
            g.FillPath(badgeBrush, path);
        }

        using (var textBrush = new SolidBrush(Color.White))
        {
            g.DrawString(badgeText, badgeFont, textBrush, badgeRect.X + badgePadX, badgeRect.Y + badgePadY, StringFormat.GenericTypographic);
        }

        using var numberFont = new Font(FontName, Scale(0.095), FontStyle.Regular, GraphicsUnit.Pixel);
        using var numberBrush = new SolidBrush(SlotNumberColor);
        using var numberFormat = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Center };
        var numberRect = new RectangleF(Padding, badgeRect.Y, Size - Padding * 2, badgeRect.Height);
        g.DrawString(view.SlotNumber.ToString(), numberFont, numberBrush, numberRect, numberFormat);

        return badgeRect.Bottom;
    }

    /// <summary>
    /// 제목을 최대 3줄로 그린다. 넘치면 마지막 줄 끝이 "…"로 잘린다.
    /// 제목이 아직 없는 세션의 "새 세션"은 흐린 보통 굵기로 그려 실제 제목과 구분한다.
    /// </summary>
    private static void DrawTitle(Graphics g, SlotView view, float top)
    {
        const int maxLines = 3;
        FontStyle style = view.HasTitle ? FontStyle.Bold : FontStyle.Regular;
        Color color = view.HasTitle ? TitleColor : UntitledColor;

        using var font = new Font(FontName, Scale(0.15), style, GraphicsUnit.Pixel);
        float lineHeight = font.GetHeight(g) * 0.9f;
        float maxWidth = Size - Padding * 2;

        List<string> lines = WrapTitle(g, view.DisplayTitle, font, maxWidth, maxLines);

        using var brush = new SolidBrush(color);
        float y = top + Scale(0.035);
        foreach (string line in lines)
        {
            g.DrawString(line, font, brush, Padding, y, StringFormat.GenericTypographic);
            y += lineHeight;
        }
    }

    /// <summary>
    /// GDI+는 한글을 글자 단위로 줄바꿈해서 "뼈/대"처럼 단어가 갈린다.
    /// 시안처럼 띄어쓰기 단위로 줄을 바꾸고, 한 줄보다 긴 단어만 글자 단위로 자른다.
    /// </summary>
    private static List<string> WrapTitle(Graphics g, string text, Font font, float maxWidth, int maxLines)
    {
        var lines = new List<string>();
        string current = "";

        foreach (string word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate = current.Length == 0 ? word : current + " " + word;
            if (TextWidth(g, candidate, font) <= maxWidth)
            {
                current = candidate;
                continue;
            }

            if (current.Length > 0)
            {
                lines.Add(current);
                current = "";
            }

            if (TextWidth(g, word, font) <= maxWidth)
            {
                current = word;
                continue;
            }

            foreach (char letter in word)
            {
                if (current.Length > 0 && TextWidth(g, current + letter, font) > maxWidth)
                {
                    lines.Add(current);
                    current = "";
                }

                current += letter;
            }
        }

        if (current.Length > 0)
        {
            lines.Add(current);
        }

        if (lines.Count <= maxLines)
        {
            return lines;
        }

        List<string> kept = lines.GetRange(0, maxLines);
        string last = kept[maxLines - 1];
        while (last.Length > 0 && TextWidth(g, last + "…", font) > maxWidth)
        {
            last = last.Substring(0, last.Length - 1);
        }

        kept[maxLines - 1] = last.TrimEnd() + "…";
        return kept;
    }

    private static float TextWidth(Graphics g, string text, Font font)
    {
        return g.MeasureString(text, font, PointF.Empty, StringFormat.GenericTypographic).Width;
    }

    /// <summary>
    /// 왼쪽 아래 상태 글자와 오른쪽 아래 프로젝트 폴더 이름을 그린다.
    /// </summary>
    private static void DrawBottomRow(Graphics g, SlotView view)
    {
        using var stateFont = new Font(FontName, Scale(0.11), FontStyle.Bold, GraphicsUnit.Pixel);
        using var projectFont = new Font(FontName, Scale(0.085), FontStyle.Regular, GraphicsUnit.Pixel);

        string label = StateLabel(view.State);
        float rowHeight = stateFont.GetHeight(g);
        float y = Size - Scale(0.045) - rowHeight;

        SizeF labelSize = g.MeasureString(label, stateFont, PointF.Empty, StringFormat.GenericTypographic);
        using (var stateBrush = new SolidBrush(StateTextColor(view.State)))
        {
            g.DrawString(label, stateFont, stateBrush, Padding, y, StringFormat.GenericTypographic);
        }

        float projectLeft = Padding + labelSize.Width + Scale(0.035);
        var projectRect = new RectangleF(projectLeft, y, Size - Padding - projectLeft, rowHeight);
        using var projectFormat = new StringFormat
        {
            Alignment = StringAlignment.Far,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };
        using var projectBrush = new SolidBrush(ProjectColor);
        g.DrawString(view.ProjectName, projectFont, projectBrush, projectRect, projectFormat);
    }

    private static string StateLabel(SessionState state)
    {
        switch (state)
        {
            case SessionState.Working:
                return "작업중";
            case SessionState.NeedsInput:
                return "입력 필요";
            case SessionState.Done:
                return "완료";
            default:
                return "대기";
        }
    }

    private static Color StateTextColor(SessionState state)
    {
        switch (state)
        {
            case SessionState.Working:
                return Pink;
            case SessionState.NeedsInput:
                return Yellow;
            case SessionState.Done:
                return Green;
            default:
                return IdleTextColor;
        }
    }

    private static GraphicsPath RoundedRectangle(RectangleF rect, float radius)
    {
        float diameter = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
        path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
        path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }
}
