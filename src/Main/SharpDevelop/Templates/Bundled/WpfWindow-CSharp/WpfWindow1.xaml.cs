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
/// Interaction logic for WpfWindow1.xaml
/// </summary>
public partial class WpfWindow1 : Window
{
    public WpfWindow1()
    {
        InitializeComponent();
    }
}
#else
namespace Company.ItemNamespace
{
    /// <summary>
    /// Interaction logic for WpfWindow1.xaml
    /// </summary>
    public partial class WpfWindow1 : Window
    {
        public WpfWindow1()
        {
            InitializeComponent();
        }
    }
}
#endif
