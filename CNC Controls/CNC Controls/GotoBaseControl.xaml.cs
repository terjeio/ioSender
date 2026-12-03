/*
 * GotoControl.xaml.cs - part of CNC Controls library
 *
 * v0.48 / 2026-09-08 / Io Engineering (Terje Io)
 *
 */

/*

Copyright (c) 2020-2026, Io Engineering (Terje Io)
All rights reserved.

Redistribution and use in source and binary forms, with or without modification,
are permitted provided that the following conditions are met:

· Redistributions of source code must retain the above copyright notice, this
list of conditions and the following disclaimer.

· Redistributions in binary form must reproduce the above copyright notice, this
list of conditions and the following disclaimer in the documentation and/or
other materials provided with the distribution.

· Neither the name of the copyright holder nor the names of its contributors may
be used to endorse or promote products derived from this software without
specific prior written permission.

THIS SOFTWARE IS PROVIDED BY THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND
ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO, THE IMPLIED
WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE
DISCLAIMED. IN NO EVENT SHALL THE COPYRIGHT OWNER OR CONTRIBUTORS BE LIABLE FOR
ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL DAMAGES
(INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES;
LOSS OF USE, DATA, OR PROFITS; OR BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON
ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS
SOFTWARE, EVEN IF ADVISED OF THE POSSIBILITY OF SUCH DAMAGE.

*/

using System.Windows;
using System.Windows.Controls;
using System.Collections.ObjectModel;
using CNC.Core;

namespace CNC.Controls
{
    public partial class GotoBaseControl : UserControl
    {
        private string _gcs = "G54";

        public GotoBaseControl()
        {
            InitializeComponent();
            GrblWorkParameters.CoordinateSystems.CollectionChanged += CoordinateSystems_CollectionChanged;
        }

        public string CoordinateSystem { get { return _gcs; } set { _gcs = value; } }
        public ObservableCollection<CoordinateSystem> CoordinateSystems { get; set; } = new ObservableCollection<CoordinateSystem>();

        private void button_Click(object sender, RoutedEventArgs e)
        {
            if (GrblWorkParameters.Get())
            {
                if ((string)(sender as Button).Tag == "G5x")
                {
                    var cs = GrblWorkParameters.GetCoordinateSystem(CoordinateSystem);
                    if (cs != null)
                    {
                        var pos = cs.ToString(GrblInfo.AxisFlags);

                        (DataContext as GrblViewModel).ExecuteCommand("G53G0" + pos);
                    }
                }
                else
                    (DataContext as GrblViewModel).ExecuteCommand((string)(sender as Button).Tag);
            }
        }

        private void CoordinateSystems_CollectionChanged(object sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if(e.NewItems.Count == 1)
            {
                if(((CoordinateSystem)e.NewItems[0]).Code.StartsWith("G5")) {
                    CoordinateSystems.Add((CoordinateSystem)e.NewItems[0]);
                }
            }
        }
    }
}
