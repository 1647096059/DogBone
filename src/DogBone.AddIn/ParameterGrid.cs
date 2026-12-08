using System.Drawing;

namespace DogBone.AddIn;

// Captions and units share this grid's native window. Editors keep their own accessibility names.
sealed class ParameterGrid : TableLayoutPanel {
    readonly List<(Control Editor,string Caption,string? Unit)> fields=[];
    internal IReadOnlyList<(Control Editor,string Caption,string? Unit)> Fields=>fields;

    internal ParameterGrid() {
        AutoSize=true;Dock=DockStyle.Top;Margin=Padding.Empty;Padding=new Padding(12,3,12,4);
        ColumnCount=3;
        ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,100));
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,34));
    }

    internal void AddField(string caption,Control editor,string? unit) {
        int row=RowCount++;
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        editor.Margin=new Padding(0,1,0,1);
        editor.AccessibleName??=unit==null?caption:caption+" ("+unit+")";
        Controls.Add(editor,1,row);
        if(unit==null)SetColumnSpan(editor,2);
        fields.Add((editor,caption,unit));
    }

    protected override void OnPaint(PaintEventArgs e) {
        base.OnPaint(e);
        const TextFormatFlags flags=TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.EndEllipsis|
            TextFormatFlags.NoPrefix|TextFormatFlags.NoPadding;
        int gap=LogicalToDeviceUnits(4);
        foreach(var (editor,caption,unit) in fields) {
            if(!editor.Visible)continue;
            var bounds=editor.Bounds;
            var label=new Rectangle(Padding.Left,bounds.Top,Math.Max(0,bounds.Left-Padding.Left-gap),bounds.Height);
            TextRenderer.DrawText(e.Graphics,caption,Font,label,ForeColor,flags);
            if(unit==null)continue;
            var suffix=new Rectangle(bounds.Right+gap,bounds.Top,Math.Max(0,ClientSize.Width-Padding.Right-bounds.Right-gap),bounds.Height);
            TextRenderer.DrawText(e.Graphics,unit,Font,suffix,Color.DimGray,flags);
        }
    }
}
