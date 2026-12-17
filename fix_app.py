with open(r'c:\Users\evolu\Documents\Github-repo\DeskSpherePro\src\DeskSphere.App\App.xaml', 'r', encoding='utf-8') as f:
    content = f.read()

content = content.replace(
    'xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"\n             StartupUri="MainWindow.xaml">',
    'xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"\n             xmlns:local="clr-namespace:DeskSphere.App"\n             StartupUri="MainWindow.xaml">'
)

with open(r'c:\Users\evolu\Documents\Github-repo\DeskSpherePro\src\DeskSphere.App\App.xaml', 'w', encoding='utf-8') as f:
    f.write(content)

print('Done')