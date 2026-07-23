using ASControls = CarinaStudio.AppSuite.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Markup.Xaml;
using Carina.PixelViewer.Media.Profiles;
using Carina.PixelViewer.ViewModels;
using CarinaStudio;
using CarinaStudio.AppSuite;
using CarinaStudio.Controls;
using CarinaStudio.Threading;
using CarinaStudio.Windows.Input;
using Microsoft.Extensions.Logging;
using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows.Input;
using Window = Avalonia.Controls.Window;

namespace Carina.PixelViewer.Controls
{
	/// <summary>
	/// Reusable panel for editing the rendering parameters of a <see cref="Session"/>.
	/// The <see cref="Control.DataContext"/> must be a <see cref="Session"/>.
	/// </summary>
	class RenderingParametersView : UserControl<IAppSuiteApplication>
	{
		// Fields.
		readonly ContextMenu alignToIntegerMenu;
		readonly ObservableCommandState<string> canSaveAsNewProfile = new();
		readonly MutableObservableValue<bool> canShowEvaluateImageDimensionsMenu = new();
		readonly ComboBox colorSpaceComboBox;
		readonly ToggleButton evaluateImageDimensionsButton;
		readonly ContextMenu evaluateImageDimensionsMenu;
		readonly ComboBox imageRendererComboBox;
		Session? attachedSession;


		// Constructor.
		public RenderingParametersView()
		{
			this.SaveAsNewProfileCommand = new Command(this.SaveAsNewProfile, this.canSaveAsNewProfile);
			this.ShowEvaluateImageDimensionsMenuCommand = new Command(() =>
			{
				if (this.evaluateImageDimensionsMenu.PlacementTarget is null)
					this.evaluateImageDimensionsMenu.Bind(MinWidthProperty, new Binding { Path = $"{nameof(Bounds)}.{nameof(Size.Width)}", Source = this.evaluateImageDimensionsButton });
				this.evaluateImageDimensionsMenu.PlacementTarget = this.evaluateImageDimensionsButton;
				this.evaluateImageDimensionsMenu.Open(this.evaluateImageDimensionsButton);
			}, this.canShowEvaluateImageDimensionsMenu);

			AvaloniaXamlLoader.Load(this);

			this.alignToIntegerMenu = (ContextMenu)this.Resources[nameof(this.alignToIntegerMenu)].AsNonNull();
			this.colorSpaceComboBox = this.Get<ComboBox>(nameof(this.colorSpaceComboBox));
			this.evaluateImageDimensionsButton = this.Get<ToggleButton>(nameof(this.evaluateImageDimensionsButton));
			this.evaluateImageDimensionsMenu = ((ContextMenu)this.Resources[nameof(this.evaluateImageDimensionsMenu)].AsNonNull()).Also(it =>
			{
				it.Closed += (_, _) => this.SynchronizationContext.Post(() => this.evaluateImageDimensionsButton.IsChecked = false);
				it.Opened += (_, _) => this.SynchronizationContext.Post(() => this.evaluateImageDimensionsButton.IsChecked = true);
			});
			this.imageRendererComboBox = this.Get<ComboBox>(nameof(this.imageRendererComboBox));
		}


		// Attached window (via visual tree).
		Window? AttachedWindow => TopLevel.GetTopLevel(this) as Window;


		/// <inheritdoc/>
		protected override void OnAttachedToLogicalTree(LogicalTreeAttachmentEventArgs e)
		{
			base.OnAttachedToLogicalTree(e);
			this.Application.StringsUpdated += this.OnApplicationStringsUpdated;
			Media.ColorSpace.CustomNameChanged += this.OnColorSpaceCustomNameChanged;
		}


		// Called when clicking on menu item of align to integer.
		public void OnAlignToIntegerMenuItemClick(object? sender, RoutedEventArgs e)
		{
			if (this.DataContext is not Session session)
				return;
			if (sender is not MenuItem menuItem || !int.TryParse(menuItem.Tag as string, out var bytes))
				return;
			if (this.alignToIntegerMenu.PlacementTarget is not { } control)
				return;
			(control.Name switch
			{
				"alignImageHeightButton" => session.AlignImageHeightCommand,
				"alignImageWidthButton" => session.AlignImageWidthCommand,
				"alignRowStride1Button" => session.AlignRowStride1Command,
				"alignRowStride2Button" => session.AlignRowStride2Command,
				"alignRowStride3Button" => session.AlignRowStride3Command,
				_ => (ICommand?)null,
			})?.TryExecute(bytes);
		}


		// Application string resources updated: refresh combo item templates.
		void OnApplicationStringsUpdated(object? sender, EventArgs e)
		{
			var imageRendererTemplate = this.imageRendererComboBox.ItemTemplate;
			this.imageRendererComboBox.ItemTemplate = null;
			this.imageRendererComboBox.ItemTemplate = imageRendererTemplate;
			var colorSpaceTemplate = this.colorSpaceComboBox.ItemTemplate;
			this.colorSpaceComboBox.ItemTemplate = null;
			this.colorSpaceComboBox.ItemTemplate = colorSpaceTemplate;
		}


		// Custom name of a color space changed: refresh the color space combo content.
		void OnColorSpaceCustomNameChanged(object? sender, Media.ColorSpaceEventArgs e)
		{
			var template = this.colorSpaceComboBox.ItemTemplate;
			this.colorSpaceComboBox.ItemTemplate = null;
			this.colorSpaceComboBox.ItemTemplate = template;
		}


		/// <inheritdoc/>
		protected override void OnDataContextChanged(EventArgs e)
		{
			base.OnDataContextChanged(e);
			if (this.attachedSession is not null)
			{
				this.attachedSession.PropertyChanged -= this.OnSessionPropertyChanged;
				this.canSaveAsNewProfile.Unbind();
			}
			this.attachedSession = this.DataContext as Session;
			if (this.attachedSession is not null)
			{
				this.attachedSession.PropertyChanged += this.OnSessionPropertyChanged;
				this.canSaveAsNewProfile.Bind(this.attachedSession.SaveAsNewProfileCommand, "");
				this.canShowEvaluateImageDimensionsMenu.Update(this.attachedSession.IsSourceOpened);
			}
			else
				this.canShowEvaluateImageDimensionsMenu.Update(false);
		}


		/// <inheritdoc/>
		protected override void OnDetachedFromLogicalTree(LogicalTreeAttachmentEventArgs e)
		{
			this.Application.StringsUpdated -= this.OnApplicationStringsUpdated;
			Media.ColorSpace.CustomNameChanged -= this.OnColorSpaceCustomNameChanged;
			base.OnDetachedFromLogicalTree(e);
		}


		// Called when property of attached session changed.
		void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			if (e.PropertyName == nameof(Session.IsSourceOpened) && this.attachedSession is not null)
				this.canShowEvaluateImageDimensionsMenu.Update(this.attachedSession.IsSourceOpened);
		}


		// Save current parameters as a new profile.
		async void SaveAsNewProfile()
		{
			if (this.DataContext is not Session session)
			{
				this.Logger.LogError("No session to save as new profile");
				return;
			}
			if (this.AttachedWindow is not { } window)
			{
				this.Logger.LogError("No window to show dialog");
				return;
			}
			var name = session.GenerateNameForNewProfile();
			while (true)
			{
				name = await new ASControls.TextInputDialog()
				{
					InitialText = name,
					Message = this.GetResourceObservable("String/SessionControl.InputNameOfProfile"),
				}.ShowDialog(window);
				if (string.IsNullOrWhiteSpace(name))
					return;
				if (ImageRenderingProfiles.ValidateNewUserDefinedProfileName(name))
					break;
				await new ASControls.MessageDialog()
				{
					Icon = ASControls.MessageDialogIcon.Warning,
					Message = string.Format(this.Application.GetStringNonNull("SessionControl.DuplicateNameOfProfile"), name),
				}.ShowDialog(window);
			}
			session.SaveAsNewProfileCommand.Execute(name);
		}


		/// <summary>Command to save parameters as a new profile.</summary>
		public ICommand SaveAsNewProfileCommand { get; }


		// Show menu of aligning to integer.
		public void ShowAlignToIntegerMenu(object? parameters)
		{
			if (parameters is not Control control)
				return;
			this.alignToIntegerMenu.PlacementTarget = control;
			this.alignToIntegerMenu.Open(control);
		}


		// Show color space info.
		public void ShowColorSpaceInfo()
		{
			if (this.DataContext is not Session session || this.AttachedWindow is not { } window)
				return;
			var colorSpace = session.ColorSpace;
			_ = new ColorSpaceInfoDialog
			{
				ColorSpace = colorSpace,
				IsReadOnly = !colorSpace.IsUserDefined,
			}.ShowDialog(window);
		}


		// Show color space management settings in application options.
		public void ShowColorSpaceManagementOptions()
		{
			if (this.AttachedWindow is { } window)
				this.Application.ShowApplicationOptionsDialogAsync(window, nameof(ApplicationOptionsDialogSection.ColorSpaceManagement));
		}


		/// <summary>Command to show the image-dimensions evaluation menu.</summary>
		public ICommand ShowEvaluateImageDimensionsMenuCommand { get; }
	}
}
