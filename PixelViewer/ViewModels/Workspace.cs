using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Carina.PixelViewer.Media;
using Carina.PixelViewer.Media.Profiles;
using CarinaStudio;
using CarinaStudio.AppSuite.ViewModels;
using CarinaStudio.Collections;
using CarinaStudio.Configuration;
using CarinaStudio.Threading;
using CarinaStudio.ViewModels;
using CarinaStudio.Windows.Input;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Text.Json;
using System.Threading.Tasks;

namespace Carina.PixelViewer.ViewModels
{
	/// <summary>
	/// Workspace.
	/// </summary>
	class Workspace : MainWindowViewModel, ISessionOwner
	{
		/// <summary>
		/// Property of <see cref="ActivatedSession"/>.
		/// </summary>
		public static readonly ObservableProperty<IWorkspaceItem?> ActivatedSessionProperty = ObservableProperty.Register<Workspace, IWorkspaceItem?>(nameof(ActivatedSession));
		/// <summary>
		/// Property of <see cref="EffectiveScreenColorSpace"/>.
		/// </summary>
		public static readonly ObservableProperty<ColorSpace> EffectiveScreenColorSpaceProperty = ObservableProperty.Register<Workspace, ColorSpace>(nameof(EffectiveScreenColorSpace), ColorSpace.Default);
		/// <summary>
		/// Property of <see cref="Window"/>.
		/// </summary>
		public static readonly ObservableProperty<Window?> WindowProperty = ObservableProperty.Register<Workspace, Window?>(nameof(Window), null);


		// Constants.
		const int UpdateEffectiveScreenColorSpaceInterval = 1000;


		// Fields.
		Screen? currentScreen;
		IDisposable? sessionActivationToken;
		readonly ObservableList<IWorkspaceItem> items = new ObservableList<IWorkspaceItem>();
		readonly ScheduledAction updateEffectiveScreenColorSpaceAction;
		readonly Observer<Rect> windowBoundsObserver;
		IDisposable? windowBoundsObserverToken;
		readonly Observer<bool> windowIsActiveObserver;
		IDisposable? windowIsActiveObserverToken;


		/// <summary>
		/// Initialize new <see cref="Workspace"/> instance.
		/// </summary>
		/// <param name="savedState">Saved state in JSON format.</param>
		public Workspace(JsonElement? savedState)
		{
			// setup properties
			this.Sessions = ListExtensions.AsReadOnly(this.items);

			// setup actions
			this.updateEffectiveScreenColorSpaceAction = new(async () =>
			{
				// check state
				if (this.IsDisposed)
					return;
				var window = this.GetValue(WindowProperty);
				if (window == null || !window.IsActive)
					return;
				var screen = window.Screens.ScreenFromVisual(window);
				if (screen == null || screen.Bounds == this.currentScreen?.Bounds)
					return;
				
				// get screen color space
				this.currentScreen = screen;
				ColorSpace screenColorSpace;
				if (!ColorSpace.IsSystemScreenColorSpaceSupported || !this.Settings.GetValueOrDefault(SettingKeys.UseSystemScreenColorSpace))
					ColorSpace.TryGetColorSpace(this.Settings.GetValueOrDefault(SettingKeys.ScreenColorSpaceName), out screenColorSpace);
				else
				{
					try
					{
						screenColorSpace = await ColorSpace.GetSystemScreenColorSpaceAsync(window);
					}
					catch (Exception ex)
					{
						this.Logger.LogError(ex, "Unable to get system screen color space, fall-back to color space in settings");
						ColorSpace.TryGetColorSpace(this.Settings.GetValueOrDefault(SettingKeys.ScreenColorSpaceName), out screenColorSpace);
					}
				}
				this.Logger.LogDebug("Screen color space is '{screenColorSpace}'", screenColorSpace);

				// update state
				if (!this.IsDisposed)
					this.SetValue(EffectiveScreenColorSpaceProperty, screenColorSpace);
			});
			this.windowBoundsObserver = new(_ => 
				this.updateEffectiveScreenColorSpaceAction.Schedule(UpdateEffectiveScreenColorSpaceInterval));
			this.windowIsActiveObserver = new(isActive => 
			{
				if (isActive)
				{
					this.currentScreen = null;
					this.updateEffectiveScreenColorSpaceAction.Reschedule();
				}
			});
			
			// attach to settings
			this.Settings.SettingChanged += this.OnSettingChanged;

			// restore state
			savedState?.Let(savedState =>
			{
				// check saved state
				if (savedState.ValueKind != JsonValueKind.Object)
					return;

				this.Logger.LogWarning("Start restoring state");

				// restore items (session or comparison)
				if (savedState.TryGetProperty(nameof(Sessions), out var jsonProperty) && jsonProperty.ValueKind == JsonValueKind.Array)
				{
					foreach (var jsonValue in jsonProperty.EnumerateArray())
					{
						var type = jsonValue.ValueKind == JsonValueKind.Object && jsonValue.TryGetProperty("Type", out var typeJson)
							? typeJson.GetString()
							: "Session";
						if (type == "Comparison")
						{
							var comparison = new ComparisonSession(this.Application, jsonValue) { Owner = this };
							if (comparison.Images.Count == 0)
							{
								this.Logger.LogWarning("Skip restoring comparison without image");
								comparison.Dispose();
								continue;
							}
							this.AttachItem(this.items.Count, comparison);
						}
						else
							this.AttachItem(this.items.Count, new Session(this.Application, jsonValue) { Owner = this });
					}
				}

				// restore activated item
				if (savedState.TryGetProperty(nameof(ActivatedSession), out jsonProperty)
					&& jsonProperty.TryGetInt32(out var intValue)
					&& intValue >= 0
					&& intValue < this.items.Count)
				{
					this.SetValue(ActivatedSessionProperty, this.items[intValue]);
				}

				this.Logger.LogWarning("State restored, item count: {count}", this.items.Count);
			});
		}


		/// <summary>
		/// Get or set activated workspace item (single-image session or comparison).
		/// </summary>
		public IWorkspaceItem? ActivatedSession
		{
			get => this.GetValue(ActivatedSessionProperty);
			set => this.SetValue(ActivatedSessionProperty, value);
		}


		// Attach an item (session or comparison) at index and subscribe to its changes.
		void AttachItem(int index, IWorkspaceItem item)
		{
			item.PropertyChanged += this.OnItemPropertyChanged;
			this.items.Insert(index, item);
			this.Logger.LogDebug("Attach item {item} at {index}, count: {count}", item, index, this.items.Count);
		}


		/// <summary>
		/// Attach given <see cref="Session"/> to this instance.
		/// </summary>
		/// <param name="index">Index of session to be placed in <see cref="Sessions"/>.</param>
		/// <param name="session"><see cref="Session"/> to attach.</param>
		public void AttachSession(int index, Session session)
        {
			// check state
			this.VerifyAccess();
			this.VerifyDisposed();
			if (session.Owner == this)
				return;

			// check parameter
			if (index < 0 || index > this.items.Count)
				throw new ArgumentOutOfRangeException();

			// detach from current workspace
			(session.Owner as Workspace)?.DetachSession(session);

			// attach
			session.Owner = this;
			this.AttachItem(index, session);
		}


		/// <summary>
		/// Create new session.
		/// </summary>
		/// <param name="index">Index of created session to be put in <see cref="Sessions"/>.</param>
		/// <returns>Created <see cref="Session"/>.</returns>
		public Session CreateAndAttachSession(int index)
		{
			// check state
			this.VerifyAccess();
			this.VerifyDisposed();

			// create session
			var session = new Session(this.Application, null);
			this.Logger.LogDebug("Create session {session}", session);

			// attach
			this.AttachSession(index, session);

			// complete
			return session;
		}


		/// <summary>
		/// Create new session.
		/// </summary>
		/// <param name="fileName">Name of source image file.</param>
		/// <returns>Created <see cref="Session"/>.</returns>
		public Session CreateAndAttachSession(string? fileName = null) =>
			this.CreateAndAttachSession(this.items.Count, fileName);


		/// <summary>
		/// Create new session.
		/// </summary>
		/// <param name="index">Index of created session to be put in <see cref="Sessions"/>.</param>
		/// <param name="fileName">Name of source image file.</param>
		/// <returns>Created <see cref="Session"/>.</returns>
		public Session CreateAndAttachSession(int index, string? fileName)
		{
			// check state
			this.VerifyAccess();
			this.VerifyDisposed();

			// create session
			var session = this.CreateAndAttachSession(index);

			// open file
			if (fileName != null)
			{
				this.Logger.LogDebug("Open '{fileName}' after creating {session}", fileName, session);
				if (!session.OpenSourceFileCommand.TryExecute(fileName))
					this.Logger.LogError("Unable to open '{fileName}' after creating {session}", fileName, session);
			}

			// complete
			return session;
		}


		/// <summary>
		/// Create new session.
		/// </summary>
		/// <param name="index">Index of created session to be put in <see cref="Sessions"/>.</param>
		/// <param name="fileName">Name of source image file.</param>
		/// <param name="profile">Initial profile.</param>
		/// <returns>Created <see cref="Session"/>.</returns>
		public Session CreateAndAttachSession(int index, string fileName, ImageRenderingProfile profile) => this.CreateAndAttachSession(index, fileName).Also(it =>
		{
			it.Profile = profile;
		});


		/// <summary>
		/// Create a comparison session from 2..4 image files and attach it as a new tab.
		/// </summary>
		/// <param name="fileNames">Names of source image files.</param>
		/// <param name="profile">Optional rendering profile applied to every image.</param>
		/// <returns>Created <see cref="ComparisonSession"/>.</returns>
		public ComparisonSession CreateAndAttachComparisonSession(IReadOnlyList<string> fileNames, ImageRenderingProfile? profile = null)
		{
			this.VerifyAccess();
			this.VerifyDisposed();
			var comparison = new ComparisonSession(this.Application, fileNames, profile) { Owner = this };
			this.Logger.LogDebug("Create comparison session {session} with {count} images", comparison, fileNames.Count);
			this.AttachItem(this.items.Count, comparison);
			return comparison;
		}


		/// <summary>
		/// Detach given <see cref="Session"/> and close it.
		/// </summary>
		/// <param name="session">Session to close.</param>
		public async Task DetachAndCloseSession(Session session)
		{
			// check state
			this.VerifyAccess();
			this.VerifyDisposed();
			if (session.Owner != this)
				return;

			// detach
			this.DetachSession(session);

			// wait for completion
			await this.WaitForNecessaryTaskAsync(session.WaitForNecessaryTasksAsync());

			// dispose session
			session.Dispose();
		}


		/// <summary>
		/// Detach and close any workspace item (session or comparison).
		/// </summary>
		/// <param name="item">Item to close.</param>
		public async Task DetachAndCloseSession(IWorkspaceItem item)
		{
			this.VerifyAccess();
			if (item is Session session)
			{
				await this.DetachAndCloseSession(session);
				return;
			}
			if (!this.items.Contains(item))
				return;

			// detach
			this.DetachItem(item);

			// wait for completion
			await this.WaitForNecessaryTaskAsync(item.WaitForNecessaryTasksAsync());

			// dispose
			(item as IDisposable)?.Dispose();
		}


		/// <summary>
		/// Attach given workspace item (session or comparison) to this instance.
		/// </summary>
		/// <param name="index">Index of item to be placed in <see cref="Sessions"/>.</param>
		/// <param name="item">Item to attach.</param>
		public void AttachWorkspaceItem(int index, IWorkspaceItem item)
		{
			// check state
			this.VerifyAccess();
			this.VerifyDisposed();
			if (item is Session session)
			{
				this.AttachSession(index, session);
				return;
			}
			if (item is not ComparisonSession comparison)
				throw new ArgumentException($"Unsupported workspace item: {item}.");
			if (comparison.Owner == this)
				return;

			// check parameter
			if (index < 0 || index > this.items.Count)
				throw new ArgumentOutOfRangeException();

			// detach from current workspace
			(comparison.Owner as Workspace)?.DetachItem(comparison);

			// attach
			comparison.Owner = this;
			this.AttachItem(index, comparison);
		}


		/// <summary>
		/// Detach given workspace item (session or comparison) from this instance.
		/// </summary>
		/// <param name="item">Item to detach.</param>
		public void DetachItem(IWorkspaceItem item)
		{
			// check state
			this.VerifyAccess();
			if (item is Session session)
			{
				this.DetachSession(session);
				return;
			}
			if (!this.items.Contains(item))
				return;

			// deactivate
			if (this.ActivatedSession == item && !this.IsDisposed)
				this.ActivatedSession = null;

			// detach
			item.PropertyChanged -= this.OnItemPropertyChanged;
			(item as ComparisonSession)?.Let(it => it.Owner = null);
			this.items.Remove(item);
			this.Logger.LogDebug("Detach item {item}, count: {count}", item, this.items.Count);
		}


		/// <summary>
		/// Detach given <see cref="Session"/> from this instance.
		/// </summary>
		/// <param name="session"><see cref="Session"/> to detach.</param>
		public void DetachSession(Session session)
        {
			// check state
			this.VerifyAccess();
			if (session.Owner != this)
				return;

			// deactivate
			if (this.ActivatedSession == session && !this.IsDisposed)
				this.ActivatedSession = null;

			// detach
			session.PropertyChanged -= this.OnItemPropertyChanged;
			session.Owner = null;
			this.items.Remove(session);
			this.Logger.LogDebug("Detach session {session}, count: {count}", session, this.items.Count);
		}


		// Dispose.
		protected override void Dispose(bool disposing)
		{
			// close all items
			foreach (var item in this.items)
			{
				this.Logger.LogWarning("Close item {item} when disposing workspace", item);
				item.PropertyChanged -= this.OnItemPropertyChanged;
				(item as IDisposable)?.Dispose();
			}
			this.items.Clear();

			// detach from settings
			this.Settings.SettingChanged -= this.OnSettingChanged;

			// call base
			base.Dispose(disposing);
		}


		/// <summary>
		/// Get effective screen color space.
		/// </summary>
		public ColorSpace EffectiveScreenColorSpace => this.GetValue(EffectiveScreenColorSpaceProperty);


		/// <inheritdoc/>
		public IObservable<ColorSpace> GetEffectiveScreenColorSpaceObservable() =>
			this.GetValueAsObservable(EffectiveScreenColorSpaceProperty);


		/// <summary>
		/// Move given item in <see cref="Sessions"/>.
		/// </summary>
		/// <param name="index">Index of item to be moved.</param>
		/// <param name="newIndex">Index of new position in <see cref="Sessions"/> before moving.</param>
		public void MoveSession(int index, int newIndex)
		{
			this.VerifyAccess();
			if (index < 0 || index >= this.items.Count)
				throw new ArgumentOutOfRangeException();
			if (newIndex < 0 || newIndex >= this.items.Count)
				throw new ArgumentOutOfRangeException();
			if (index == newIndex)
				return;
			this.items.Move(index, newIndex);
		}


		// Property changed.
        protected override void OnPropertyChanged(ObservableProperty property, object? oldValue, object? newValue)
        {
            base.OnPropertyChanged(property, oldValue, newValue);
			if (property == ActivatedSessionProperty)
			{
				// deactivate
				this.sessionActivationToken = this.sessionActivationToken.DisposeAndReturnNull();

				// check value
				var newItem = (newValue as IWorkspaceItem);
				if (newItem != null && !this.items.Contains(newItem))
				{
					this.Logger.LogError("Invalid item: {newItem}", newItem);
					this.SynchronizationContext.Post(() => this.ActivatedSession = null);
					return;
				}

				// activate
				if (newItem != null)
				{
					this.Logger.LogDebug("Activate item {newItem}", newItem);
					this.sessionActivationToken = newItem.Activate();
				}
				this.InvalidateTitle();
			}
			else if (property == WindowProperty)
			{
				this.windowBoundsObserverToken = this.windowBoundsObserverToken.DisposeAndReturnNull();
				this.windowIsActiveObserverToken = this.windowIsActiveObserverToken.DisposeAndReturnNull();
				(oldValue as Window)?.Let(it =>
					it.PositionChanged -= this.OnWindowPositionChanged);
				(newValue as Window)?.Let(it =>
				{
					this.windowBoundsObserverToken = it.GetObservable(Visual.BoundsProperty).Subscribe(this.windowBoundsObserver);
					this.windowIsActiveObserverToken = it.GetObservable(WindowBase.IsActiveProperty).Subscribe(this.windowIsActiveObserver);
					it.PositionChanged += this.OnWindowPositionChanged;
				});
				this.updateEffectiveScreenColorSpaceAction.Reschedule();
			}
        }


        // Called when property of an item changed.
        void OnItemPropertyChanged(object? sender, PropertyChangedEventArgs e)
		{
			if (sender is not IWorkspaceItem item)
				return;
			if (e.PropertyName == nameof(item.Title) && item == this.ActivatedSession)
				this.InvalidateTitle();
		}


		// Called when application setting changed.
		void OnSettingChanged(object? sender, SettingChangedEventArgs e)
		{
			if (e.Key == SettingKeys.ScreenColorSpaceName)
			{
				if (!ColorSpace.IsSystemScreenColorSpaceSupported || !this.Settings.GetValueOrDefault(SettingKeys.UseSystemScreenColorSpace))
					this.updateEffectiveScreenColorSpaceAction.Reschedule();
			}
			else if (e.Key == SettingKeys.UseSystemScreenColorSpace)
			{
				if ((bool)e.Value && ColorSpace.IsSystemScreenColorSpaceSupported)
					this.updateEffectiveScreenColorSpaceAction.Reschedule();
			}
		}


		// Update title.
        protected override string OnUpdateTitle() => this.ActivatedSession?.Let(it => 
	        $"PixelViewer - {it.Title}") ?? "PixelViewer";


		// Called when window position changed.
		void OnWindowPositionChanged(object? sender, EventArgs e) =>
			this.updateEffectiveScreenColorSpaceAction.Schedule(UpdateEffectiveScreenColorSpaceInterval);


		/// <inheritdoc/>
		public IEnumerable<Session> OwnedSessions
		{
			get
			{
				foreach (var item in this.items)
				{
					if (item is Session session)
						yield return session;
					else if (item is ComparisonSession comparison)
					{
						foreach (var child in comparison.Images)
							yield return child;
					}
				}
			}
		}


		/// <inheritdoc/>
        public override bool SaveState(Utf8JsonWriter writer)
        {
			// start object
			writer.WriteStartObject();

			// save items
			writer.WritePropertyName(nameof(Sessions));
			writer.WriteStartArray();
			foreach (var item in this.items)
				item.SaveState(writer);
			writer.WriteEndArray();

			// save activated item
			var index = this.ActivatedSession != null ? this.items.IndexOf(this.ActivatedSession) : -1;
			if (index >= 0)
				writer.WriteNumber(nameof(ActivatedSession), index);

			// complete
			writer.WriteEndObject();
			return true;
		}


        /// <summary>
        /// Get all workspace items (single-image sessions and comparisons).
        /// </summary>
        public IList<IWorkspaceItem> Sessions { get; }


		/// <summary>
		/// Get or set window which contains the workspace.
		/// </summary>
		public Window? Window
		{
			get => this.GetValue(WindowProperty);
			set => this.SetValue(WindowProperty, value);
		}
	}
}
