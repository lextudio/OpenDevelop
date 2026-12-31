#if (ImplicitUsings != "enable" && ImplicitUsings != "true")
using System;
using System.Collections.Generic;
using System.Linq;
#endif
using System.Text;
#if (ImplicitUsings != "enable" && ImplicitUsings != "true")
using System.Threading.Tasks;
#endif
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;

#if (fileScopedNamespace)
namespace Company.ItemNamespace;

/// <summary>
/// Interaction logic for WpfUserControl1.xaml
/// </summary>
#if (UseWindowsForms == "true")
public partial class WpfUserControl1 : System.Windows.Controls.UserControl
#else
public partial class WpfUserControl1 : UserControl
#endif
{
    public WpfUserControl1()
    {
        InitializeComponent();
    }
}
#else
namespace Company.ItemNamespace
{
    /// <summary>
    /// Interaction logic for WpfUserControl1.xaml
    /// </summary>
#if (UseWindowsForms == "true")
    public partial class WpfUserControl1 : System.Windows.Controls.UserControl
#else
    public partial class WpfUserControl1 : UserControl
#endif
    {
        public WpfUserControl1()
        {
            InitializeComponent();
        }
    }
}
#endif
