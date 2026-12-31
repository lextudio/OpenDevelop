#if (ImplicitUsings != "enable" && ImplicitUsings != "true")
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

#endif
#if (fileScopedNamespace)
namespace Company.ItemNamespace;

public partial class FormsUserControl1 : UserControl
{
    public FormsUserControl1()
    {
        InitializeComponent();
    }
}
#else
namespace Company.ItemNamespace
{
    public partial class FormsUserControl1 : UserControl
    {
        public FormsUserControl1()
        {
            InitializeComponent();
        }
    }
}
#endif
