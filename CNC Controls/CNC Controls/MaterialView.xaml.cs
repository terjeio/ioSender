/*
 * MaterialView.xaml.cs - part of CNC Controls library
 *
 * v0.48 / 2026-10-24 / Io Engineering (Terje Io)
 *
 */

/*

Copyright (c) 2026, Io Engineering (Terje Io)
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
using System.ComponentModel;
using CNC.Core;
using System.Threading;

namespace CNC.Controls
{
    /// <summary>
    /// Interaction logic for MaterialView.xaml
    /// </summary>
    public partial class MaterialView : UserControl, ICNCView
    {
        Material selectedMaterial = new Material();
        private GrblViewModel parameters = new GrblViewModel();

        public MaterialView()
        {
            InitializeComponent();
        }

        private GrblViewModel Grbl { get { return DataContext as GrblViewModel; } }

        public Material material { get; private set; } = new Material();

        public static readonly DependencyProperty CanDeleteProperty = DependencyProperty.Register(nameof(CanDelete), typeof(bool), typeof(MaterialView), new PropertyMetadata(false));
        public bool CanDelete
        {
            get { return (bool)GetValue(CanDeleteProperty); }
            set { SetValue(CanDeleteProperty, value); }
        }

        #region Methods and properties required by CNCView interface

        public ViewType ViewType { get { return ViewType.Materials; } }
        public bool CanEnable { get { return !Grbl.IsGCLock; } }

        public void Activate(bool activate, ViewType chgMode)
        {
            if (activate)
            {
                Comms.com.DataReceived += parameters.DataReceived;

                using (new UIUtils.WaitCursor())
                {
                    GrblMaterials.Get(parameters);
                }

                ctxMenu.DataContext = this; // hack
                dgrMaterials.ItemsSource = new ObservableCollection<Material>(from material in GrblMaterials.Materials select material);
                //   dgrTools.ItemsSource = new ObservableCollection<Material>(from material in GrblMaterials.Materials orderby material.Id select material);
                dgrMaterials.Items.SortDescriptions.Add(new SortDescription(nameof(Material.Id), ListSortDirection.Ascending));
                dgrMaterials.SelectedIndex = 0;
            }
            else
            {
                Comms.com.DataReceived -= parameters.DataReceived;
                dgrMaterials.ItemsSource = null;
            }
        }

        public void CloseFile()
        {
        }

        public void Setup(UIViewModel model, AppConfig profile)
        {
        }

        #endregion

        #region UIEvents

        private void dgrTools_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.AddedItems.Count == 1)
            {
                selectedMaterial = (Material)e.AddedItems[0];
                material.Set(selectedMaterial);
            }
            else
                selectedMaterial = null;

            CanDelete = selectedMaterial != null && selectedMaterial.CanDelete;
        }

        private void btnAction_Click(object sender, RoutedEventArgs e)
        {
            var last_id = Grbl.MaterialId;
            bool exists = GrblMaterials.Exists(material.Id);

            Material.Action action = (Material.Action)int.Parse((string)(e.Source as Button).Tag);
            if (selectedMaterial != null) switch (action)
            {
                case Material.Action.AddTemporary:
                    if (exists && material.Id > Material.MaxPersistentId)
                    {
                        MessageBox.Show(string.Format((string)FindResource("MaterialTmpExists"), material.Id), "ioSender", MessageBoxButton.OK, MessageBoxImage.Exclamation);
                        return;
                    }
                    break;

                    case Material.Action.AddIfNotExists:
                    if (exists || material.Id > Material.MaxPersistentId)
                    {
                        MessageBox.Show(string.Format((string)FindResource("MaterialExists"), material.Id), "ioSender", MessageBoxButton.OK, MessageBoxImage.Exclamation);
                        return;
                    }
                    break;

                case Material.Action.AddOrUpdate:
                        if (material.Id > Material.MaxPersistentId && !exists)
                        {
                            MessageBox.Show(string.Format((string)FindResource("MaterialNoTmpExists"), material.Id), "ioSender", MessageBoxButton.OK, MessageBoxImage.Exclamation);
                            return;
                        }
                    break;
            }

            if(WaitFor.Response(Grbl, material.ToMagicComment(action))) switch (action)
            {
                case Material.Action.AddTemporary:
                    using (new UIUtils.WaitCursor())
                    {
                        /*
                        int last_id;
                        Material add = GrblMaterials.FindLast();
                        last_id = add == null ? Material.MaxPersistentId : add.Id;
                        GrblMaterials.Get();
                        Madd = GrblMaterials.FindLast();
             
                        if (add != null && add.Id > last_id)
                        */
                        if (last_id != Grbl.MaterialId)
                        {
                            material.Id = Grbl.MaterialId;
                            Material m;
                            (dgrMaterials.ItemsSource as ObservableCollection<Material>).Add((m = new Material(material)));
                            dgrMaterials.SelectedItem = m;
                        }
                    }
                    break;

                default:
                    if (selectedMaterial == null || !exists)
                    {
                        Material m;
                        GrblMaterials.Materials.Add(new Material(material));
                        (dgrMaterials.ItemsSource as ObservableCollection<Material>).Add((m = new Material(material)));
                        dgrMaterials.SelectedItem = m;
                    }
                    else
                        selectedMaterial.Set(material);
                    break;
            }
        }

        private void Run_Select(object sender, RoutedEventArgs e)
        {
            if (selectedMaterial != null)
            {
                Grbl.ExecuteCommand(string.Format("M190P{0}", selectedMaterial.Id));
            }
        }

        private void Delete_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(string.Format((string)FindResource("MaterialDelete"), selectedMaterial.Id), "ioSender", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.Yes) == MessageBoxResult.Yes)
            {
                if(WaitFor.Response(Grbl, material.ToMagicComment(Material.Action.Delete)))
                    (dgrMaterials.ItemsSource as ObservableCollection<Material>).Remove(selectedMaterial);
            }
        }

        #endregion
    }
}
