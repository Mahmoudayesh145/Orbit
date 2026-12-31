using System;
using System.ComponentModel;
using System.Runtime.Serialization;
using System.Windows.Media;

namespace OrbitLauncher.Models
{
    /// <summary>
    /// Represents a persisted application shortcut entry in the launcher.
    /// </summary>
    [DataContract]
    public class AppEntry : INotifyPropertyChanged
    {
        private string _id;
        private string _name;
        private string _sourcePath;
        private string _targetPath;
        private string _arguments;
        private string _workingDirectory;
        private string _category;
        private string _iconFileName;
        private string _iconSource;
        private int _order;

        private ImageSource _iconImage;
        private bool _isMissing;
        private string _statusHint;

        public AppEntry()
        {
            _id = Guid.NewGuid().ToString("N");
            _name = string.Empty;
            _sourcePath = string.Empty;
            _targetPath = string.Empty;
            _arguments = string.Empty;
            _workingDirectory = string.Empty;
            _category = string.Empty;
            _iconFileName = string.Empty;
            _iconSource = string.Empty;
        }

        [DataMember(Order = 0)]
        public string Id
        {
            get { return _id; }
            set { _id = value ?? string.Empty; OnPropertyChanged("Id"); }
        }

        [DataMember(Order = 1)]
        public string Name
        {
            get { return _name; }
            set { _name = value ?? string.Empty; OnPropertyChanged("Name"); }
        }

        [DataMember(Order = 2)]
        public string SourcePath
        {
            get { return _sourcePath; }
            set { _sourcePath = value ?? string.Empty; OnPropertyChanged("SourcePath"); }
        }

        [DataMember(Order = 3)]
        public string TargetPath
        {
            get { return _targetPath; }
            set { _targetPath = value ?? string.Empty; OnPropertyChanged("TargetPath"); }
        }

        [DataMember(Order = 4)]
        public string Arguments
        {
            get { return _arguments; }
            set { _arguments = value ?? string.Empty; OnPropertyChanged("Arguments"); }
        }

        [DataMember(Order = 5)]
        public string WorkingDirectory
        {
            get { return _workingDirectory; }
            set { _workingDirectory = value ?? string.Empty; OnPropertyChanged("WorkingDirectory"); }
        }

        [DataMember(Order = 6)]
        public string Category
        {
            get { return _category; }
            set { _category = value ?? string.Empty; OnPropertyChanged("Category"); }
        }

        [DataMember(Order = 7)]
        public string IconFileName
        {
            get { return _iconFileName; }
            set { _iconFileName = value ?? string.Empty; OnPropertyChanged("IconFileName"); }
        }

        [DataMember(Order = 8)]
        public int Order
        {
            get { return _order; }
            set { _order = value; OnPropertyChanged("Order"); }
        }

        [DataMember(Order = 9)]
        public string IconSource
        {
            get { return _iconSource; }
            set { _iconSource = value ?? string.Empty; OnPropertyChanged("IconSource"); }
        }

        [IgnoreDataMember]
        public ImageSource IconImage
        {
            get { return _iconImage; }
            set { _iconImage = value; OnPropertyChanged("IconImage"); }
        }

        [IgnoreDataMember]
        public bool IsMissing
        {
            get { return _isMissing; }
            set { _isMissing = value; OnPropertyChanged("IsMissing"); }
        }

        [IgnoreDataMember]
        public string StatusHint
        {
            get { return _statusHint; }
            set { _statusHint = value; OnPropertyChanged("StatusHint"); }
        }

        public event PropertyChangedEventHandler PropertyChanged;

        protected void OnPropertyChanged(string propertyName)
        {
            PropertyChangedEventHandler handler = PropertyChanged;
            if (handler != null)
            {
                handler(this, new PropertyChangedEventArgs(propertyName));
            }
        }
    }
}
