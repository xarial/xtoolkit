//*********************************************************************
//xToolkit
//Copyright(C) 2026 Xarial Pty Limited
//Product URL: https://xtoolkit.xarial.com
//License: https://xtoolkit.xarial.com/license/
//*********************************************************************

using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using System.Windows;
using Xarial.XToolkit.Wpf.Themes;

namespace Xarial.XToolkit.Wpf.Extensions
{
    /// <summary>
    /// Additional methods of <see cref="Assembly"/>
    /// </summary>
    public static class AssemblyExtension
    {
        /// <summary>
        /// Loads specific resource from dictionary
        /// </summary>
        /// <typeparam name="T">Type of resource to load</typeparam>
        /// <param name="assm">Assembly</param>
        /// <param name="path">Path to resource file</param>
        /// <param name="name">Name of the resource</param>
        /// <param name="seal">True to seal/freeze resources</param>
        /// <returns>Instance of the resource</returns>
        public static T LoadFromResources<T>(this Assembly assm, string path, string name, bool seal = true)
            => (T)LoadFromResources(assm, path, name, seal);

        internal static object LoadFromResources(this Assembly assm, string path, object key, bool seal)
        {
            var assmName = assm.GetName();

            var dictionary = new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/{assmName.Name};v{assmName.Version};component/{path}", UriKind.Absolute)
            };

            var res = dictionary[key];

            if (seal) 
            {
                if (res is Style style)
                {
                    style.Seal();
                }
                else if (res is FrameworkTemplate template)
                {
                    template.Seal();
                }
                else if (res is Freezable freezable)
                {
                    if (freezable.CanFreeze)
                    {
                        freezable.Freeze();
                    }
                }
            }

            return res;
        }
    }
}
