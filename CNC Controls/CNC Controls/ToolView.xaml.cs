/*
 * ToolView.xaml.cs - part of CNC Controls library
 *
 * v0.48 / 2026-09-23 / Io Engineering (Terje Io)
 *
 */

/*

Copyright (c) 2018-2026, Io Engineering (Terje Io)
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

using System;
using System.Windows;
using System.Windows.Controls;
using System.Collections.ObjectModel;
using System.Linq;
using CNC.Core;
using CNC.GCode;
using System.Threading;

namespace CNC.Controls
{
    public partial class ToolView : UserControl, ICNCView
    {
        Tool selectedTool = null;
        private GrblViewModel parameters = new GrblViewModel();
        private volatile bool awaitCoord = false;
        private Action<string> GotPosition;

        public ToolView()
        {
            InitializeComponent();

            parameters.PropertyChanged += Parameters_PropertyChanged;
        }

        public Tool tool { get; private set; } = new Tool("0");

        #region Methods and properties required by CNCView interface

        public ViewType ViewType { get { return ViewType.Tools; } }
        public bool CanEnable { get { return !(DataContext as GrblViewModel).IsGCLock; } }

        public void Activate(bool activate, ViewType chgMode)
        {
            if (activate)
            {
                Comms.com.DataReceived += parameters.DataReceived;

                GrblWorkParameters.Get(parameters);

                dgrTools.ItemsSource = new ObservableCollection<Tool>(from tool in GrblWorkParameters.Tools where tool.Code != GrblConstants.NO_TOOL orderby tool.Id select tool);
                dgrTools.SelectedIndex = 0;
            }
            else
            {
                Comms.com.DataReceived -= parameters.DataReceived;
                dgrTools.ItemsSource = null;
            }
        }

        public void CloseFile()
        {
        }

        public void Setup(UIViewModel model, AppConfig profile)
        {
        }

        #endregion

        private void Parameters_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case nameof(GrblViewModel.MachinePosition):
                    if (!(awaitCoord = double.IsNaN(parameters.MachinePosition.Values[0])))
                    {
                        tool.Set(parameters.MachinePosition);
                        parameters.SuspendPositionNotifications = true;
                        parameters.Clear();
                        parameters.MachinePosition.Clear();
                        parameters.SuspendPositionNotifications = false;
                    }
                    break;
            }
        }

        #region UIEvents

        void ToolControl_Load(object sender, EventArgs e)
        {
            if (GrblInfo.LatheModeEnabled)
            {
                dgrTools.Columns[1].Header = string.Format("X offset ({0})", GrblWorkParameters.LatheMode == LatheMode.Radius ? "R" : "D");
                cvXOffset.Label = dgrTools.Columns[1].Header + ":";
            }
        }

        private void dgrTools_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.AddedItems.Count == 1)
            {
                selectedTool = (Tool)e.AddedItems[0];

                for (var i = 0; i < tool.Values.Length; i++)
                {
                    if (double.IsNaN(tool.Values[i])) tool.Values[i] = 120; // workaround for binding not propagating

                    tool.Values[i] = selectedTool.Values[i];
                }
                tool.R = selectedTool.R;
                txtTool.Text = selectedTool.Code;
            }
            else
                selectedTool = null;
        }

        // G10 L1 P- axes <R- I- J- Q-> Set Tool Table
        // L10 - ref G5x + G92 - useful for probe (G38)
        // L11 - ref g59.3 only
        // Q: 1 - 8: 1: 135, 2: 45, 3: 315, 4: 225, 5: 180, 6: 90, 7: 0, 8: 270

        void saveOffset(string axis)
        {
            string values;
            Tool newpos = new Tool(tool);

            newpos.X = GrblWorkParameters.ConvertX(GrblWorkParameters.LatheMode, GrblParserState.LatheMode, selectedTool.X);

            switch (axis)
            {
                case "R":
                    values = "R" + newpos.R.ToInvariantString();
                    break;

                case "All":
                    values = newpos.OffsetsToString(GrblInfo.AxisFlags) + (cvTipRadius.IsEnabled ? "R" + newpos.R.ToInvariantString() : string.Empty);
                    break;

                default:
                    values = newpos.OffsetsToString(GrblInfo.AxisLetterToFlag(axis));
                    break;
            }

            Comms.com.WriteCommand(string.Format("G10L1P{0}{1}", selectedTool.Code, values));
        }

        void cvOffset_Click(object sender, RoutedEventArgs e)
        {
            if (selectedTool != null)
            {
                string axisletter = (string)((CoordValueSetControl)sender).Tag;
                int axis = GrblInfo.AxisLetterToIndex(axisletter);
                if (axis == -1)
                    selectedTool.R = tool.R;
                else
                    selectedTool.Values[axis] = tool.Values[axis];

                saveOffset(axisletter);
            }
        }

        private void btnSetAll_Click(object sender, RoutedEventArgs e)
        {
            if (selectedTool != null)
            {
                selectedTool.R = tool.R;
                for (var i = 0; i < tool.Values.Length; i++)
                    selectedTool.Values[i] = tool.Values[i];
            }

            saveOffset("All");
        }

        private void btnClearAll_Click(object sender, RoutedEventArgs e)
        {
            if (selectedTool != null)
            {
                tool.R = 0d;
                for (var i = 0; i < tool.Values.Length; i++)
                    tool.Values[i] = selectedTool.Values[i] = 0d;

                saveOffset("All");
            }
        }

        private void RequestStatus()
        {
            parameters.Clear();
            if (double.IsNaN(parameters.WorkPosition.X) || true) // If not NaN then MPG is polling
                Comms.com.WriteByte(GrblLegacy.ConvertRTCommand(GrblConstants.CMD_STATUS_REPORT_ALL));
        }

        void btnCurrPos_Click(object sender, RoutedEventArgs e)
        {
            bool? res = null;
            CancellationToken cancellationToken = new CancellationToken();

            awaitCoord = true;

            parameters.OnRealtimeStatusProcessed += DataReceived;

            new Thread(() =>
            {
                res = WaitFor.AckResponse<string>(
                    cancellationToken,
                    null,
                    a => GotPosition += a,
                    a => GotPosition -= a,
                    1000, () => RequestStatus());
            }).Start();

            while (res == null)
                EventUtils.DoEvents();

            parameters.OnRealtimeStatusProcessed -= DataReceived;
        }

        #endregion

        private void DataReceived(string data)
        {
            if (awaitCoord)
            {
                Thread.Sleep(50);
                Comms.com.WriteByte(GrblLegacy.ConvertRTCommand(GrblConstants.CMD_STATUS_REPORT));
            }
            else
                GotPosition?.Invoke("ok");
        }
    }
}
