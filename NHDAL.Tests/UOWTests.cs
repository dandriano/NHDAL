using Microsoft.Extensions.DependencyInjection;
using NHDAL.Tests.Domains;
using NHDAL.EAV;
using NHDAL.EAV.Entities;
using NHDAL.Tests.Domains.Relative.Entities;
using NHibernate;
using NUnit.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace NHDAL.Tests
{
    [TestFixture]
    public class UOWTests : RegistrarBase
    {
        private UnitOfWorkFactory _db;

        [OneTimeSetUp]
        public override async Task OneTimeSetup()
        {
            await base.OneTimeSetup();

            _db = _serviceProvider.GetRequiredService<UnitOfWorkFactory>();
        }
        [SetUp]
        public void SetUp()
        {
            _db.BuildSchema();
        }
        [OneTimeTearDown]
        public override async Task OneTimeTearDown()
        {
            _db.Dispose();

            await base.OneTimeTearDown();
        }
        [Test]
        public void Basic_BuildSchemaTest()
        {
            if (!_db.TryOpenUnitOfWork(out var ctx))
            {
                Assert.Fail();
                return;
            }

            using (ctx)
            {
                Assert.That(ctx.Query<User>().ToList(), Has.Count.Zero);
            }
        }
        [Test]
        public void Basic_InsertTest()
        {
            var (users, posts, comments) = DomainsHelper.GenerateRelativeDomainData();

            if (!_db.TryOpenUnitOfWork(out var ctx))
            {
                Assert.Fail();
                return;
            }

            using (ctx)
            {
                ctx.MergeMany(users);
                ctx.Commit();
            }

            Thread.Sleep(500);

            if (!_db.TryOpenUnitOfWork(out ctx))
            {
                Assert.Fail();
                return;
            }

            using (ctx)
            {
                Assert.Multiple(() =>
                {
                    Assert.That(ctx.Query<User>().ToList(), Has.Count.EqualTo(users.Count));
                    Assert.That(ctx.Query<Post>().ToList(), Has.Count.EqualTo(posts.Count));
                    Assert.That(ctx.Query<Comment>().ToList(), Has.Count.EqualTo(comments.Count));
                });
            }
        }
        [Test]
        public void Basic_InsertEAVTest()
        {
            (var types, var attributes, var records) = DomainsHelper.GenerateEAVDomainData();
            if (!_db.TryOpenUnitOfWork(out var ctx))
            {
                Assert.Fail();
                return;
            }

            using (ctx)
            {
                ctx.MergeMany(attributes);
                ctx.MergeMany(types);
                ctx.Commit();
            }

            Thread.Sleep(500);

            if (!_db.TryOpenUnitOfWork(out ctx))
            {
                Assert.Fail();
                return;
            }

            using (ctx)
            {
                Assert.Multiple(() =>
                {
                    Assert.That(ctx.Query<Entity>().ToList(), Has.Count.EqualTo(types.Count));
                    Assert.That(ctx.Query<NHDAL.EAV.Entities.Attribute>().ToList(), Has.Count.EqualTo(attributes.Count));
                    Assert.That(ctx.Query<EntityRecord>().ToList(), Has.Count.EqualTo(records.Count));
                });
            }
        }

        [Test]
        public void EAV_RelationsReloadByRecordIdAndMaterializeCycles()
        {
            var userType = new Entity { Name = "User", Description = "Mapped user" };
            var postType = new Entity { Name = "Post", Description = "Mapped post" };
            var commentType = new Entity { Name = "Comment", Description = "Mapped comment" };
            var nameAttribute = new NHDAL.EAV.Entities.Attribute
            {
                Name = "name",
                ValueType = "string"
            };
            var textAttribute = new NHDAL.EAV.Entities.Attribute
            {
                Name = "text",
                ValueType = "string"
            };
            var postsAttribute = new NHDAL.EAV.Entities.Attribute
            {
                Name = "posts",
                ValueType = "reference",
                TargetEntityType = postType
            };
            var authorAttribute = new NHDAL.EAV.Entities.Attribute
            {
                Name = "author",
                ValueType = "reference",
                TargetEntityType = userType
            };
            userType.EntityAttributes.Add(new NHDAL.EAV.Entities.EntityAttribute { EntityType = userType, Attribute = nameAttribute });
            userType.EntityAttributes.Add(new NHDAL.EAV.Entities.EntityAttribute { EntityType = userType, Attribute = postsAttribute, Cardinality = "Many" });
            postType.EntityAttributes.Add(new NHDAL.EAV.Entities.EntityAttribute { EntityType = postType, Attribute = textAttribute });
            postType.EntityAttributes.Add(new NHDAL.EAV.Entities.EntityAttribute { EntityType = postType, Attribute = authorAttribute, Cardinality = "One" });

            EntityRecord userRecord = null!;
            EntityRecord postRecord = null!;

            if (!_db.TryOpenUnitOfWork(out var ctx))
            {
                Assert.Fail();
                return;
            }

            using (ctx)
            {
                ctx.MergeMany(new[] { userType, postType, commentType });
                ctx.MergeMany(new[] { nameAttribute, textAttribute, postsAttribute, authorAttribute });

                var projectId = Guid.NewGuid();
                userRecord = new EntityRecord { ProjectId = projectId, EntityType = userType };
                postRecord = new EntityRecord { ProjectId = projectId, EntityType = postType };
                userRecord.AttributeMap.Add(new AttributeRecord { AttributeId = nameAttribute.Id, Value = "reader" });
                postRecord.AttributeMap.Add(new AttributeRecord { AttributeId = textAttribute.Id, Value = "a post" });
                userRecord = ctx.Merge(userRecord);
                postRecord = ctx.Merge(postRecord);

                Assert.That(userRecord.Id, Is.Not.EqualTo(Guid.Empty));
                Assert.That(postRecord.Id, Is.Not.EqualTo(Guid.Empty));
                userRecord.RelationMap.Add(new EntityRecordRelation(postsAttribute.Id, postRecord.Id));
                postRecord.RelationMap.Add(new EntityRecordRelation(authorAttribute.Id, userRecord.Id));
                ctx.Commit();
            }

            if (!_db.TryOpenUnitOfWork(out ctx))
            {
                Assert.Fail();
                return;
            }

            using (ctx)
            {
                var materializer = new EavMaterializationContext(ctx, userRecord.ProjectId);
                var materializedUser = materializer.Load(userRecord.Id);
                var materializedPost = materializer.Fetch(materializedUser, postsAttribute.Id).Single();
                var materializedAuthor = materializer.Fetch(materializedPost, authorAttribute.Id).Single();
                Assert.Multiple(() =>
                {
                    Assert.That(materializedUser.GetValue<string>(nameAttribute.Id), Is.EqualTo("reader"));
                    Assert.That(materializedPost.GetValue<string>(textAttribute.Id), Is.EqualTo("a post"));
                    Assert.That(materializedAuthor, Is.SameAs(materializedUser));
                });

                materializedUser.SetValue(nameAttribute.Id, "updated reader");
                materializer.Save(materializedUser);
                ctx.Commit();
            }

            if (!_db.TryOpenUnitOfWork(out ctx))
            {
                Assert.Fail();
                return;
            }

            using (ctx)
            {
                var reloaded = new EavMaterializationContext(ctx, userRecord.ProjectId).Load(userRecord.Id);
                Assert.That(reloaded.GetValue<string>(nameAttribute.Id), Is.EqualTo("updated reader"));
            }
        }
        [Test]
        public void Basic_VersionIncrement_Test()
        {
            if (!_db.TryOpenUnitOfWork(out var ctx))
            {
                Assert.Fail();
                return;
            }

            var user = new User { Name = "McConaughey" };
            using (ctx)
            {
                user = ctx.Merge(user);
                ctx.Commit();
            }

            var initialTimestamp = user.Timestamp;
            if (!_db.TryOpenUnitOfWork(out ctx))
            {
                Assert.Fail();
                return;
            }

            using (ctx)
            {
                user = ctx.Query<User>().Single(u => u.Name == "McConaughey");
                Assert.That(initialTimestamp, Is.EqualTo(user.Timestamp));
                initialTimestamp = user.Timestamp;

                user.Name = "McConaissance";
                user = ctx.Merge(user);
                ctx.Commit();
            }

            if (!_db.TryOpenUnitOfWork(out ctx))
            {
                Assert.Fail();
                return;
            }

            using (ctx)
            {
                user = ctx.Query<User>().Single(u => u.Name == "McConaissance");
                Assert.That(user.Timestamp, Is.GreaterThan(initialTimestamp));
            }
        }
        [Test]
        public void Basic_VersionNotIncrement_ReturnsFromCache_Test()
        {
            (var users, _, _) = DomainsHelper.GenerateRelativeDomainData();
            if (!_db.TryOpenUnitOfWork(out var ctx))
            {
                Assert.Fail();
                return;
            }

            using (ctx)
            {
                users = (List<User>)ctx.MergeMany(users);
                ctx.Commit();
            }

            Thread.Sleep(1500);
            users[0].Name = "Incognito";

            if (!_db.TryOpenUnitOfWork(out ctx))
            {
                Assert.Fail();
                return;
            }

            using (ctx)
            {
                var detachedUser = ctx.Merge(users[0]);
                var targetUser = ctx.Query<User>().Single(u => users[0].Id == u.Id);
                Assert.Multiple(() =>
                {
                    Assert.That(detachedUser.Name, Is.EqualTo(targetUser.Name));
                    Assert.That(detachedUser.Timestamp, Is.EqualTo(targetUser.Timestamp));
                });
            }
        }
        [Test]
        public void Basic_VersionNotIncrement_Merge_Test()
        {
            (var users, _, _) = DomainsHelper.GenerateRelativeDomainData();
            if (!_db.TryOpenUnitOfWork(out var ctx))
            {
                Assert.Fail();
                return;
            }

            using (ctx)
            {
                users = (List<User>)ctx.MergeMany(users);
                ctx.Commit();
            }

            Thread.Sleep(1500);
            users[0].Name = "Incognito";

            if (!_db.TryOpenUnitOfWork(out ctx))
            {
                Assert.Fail();
                return;
            }

            using (ctx)
            {
                var detachedUser = users[0];
                var targetUser = ctx.Query<User>().Single(u => users[0].Id == u.Id);
                Assert.Multiple(() =>
                {
                    Assert.That(detachedUser.Name, Is.Not.EqualTo(targetUser.Name));
                    Assert.That(detachedUser.Timestamp, Is.EqualTo(targetUser.Timestamp));
                });
                detachedUser = ctx.Merge(users[0]);
                Assert.Multiple(() =>
                {
                    Assert.That(detachedUser.Name, Is.EqualTo(targetUser.Name));
                    Assert.That(detachedUser.Timestamp, Is.EqualTo(targetUser.Timestamp));
                });
            }
        }
        [Test]
        public void Basic_VersionIncrement_ReturnsFromCache_Test()
        {
            (var users, _, _) = DomainsHelper.GenerateRelativeDomainData();
            if (!_db.TryOpenUnitOfWork(out var ctx))
            {
                Assert.Fail();
                return;
            }

            using (ctx)
            {
                users = (List<User>)ctx.MergeMany(users);
                ctx.Commit();
            }

            var detachedUser = users[0];
            detachedUser.Name = "Incognito";
            Thread.Sleep(1500);
            if (!_db.TryOpenUnitOfWork(out ctx))
            {
                Assert.Fail();
                return;
            }

            using (ctx)
            {
                var targetConcurrentUser = ctx.Query<User>()
                                              .Single(u => users[0].Id == u.Id);
                targetConcurrentUser.Name = "ConcurrentIncognito";
                targetConcurrentUser = ctx.Merge(targetConcurrentUser);
                ctx.Commit();

                Assert.Multiple(() =>
                {
                    Assert.That(detachedUser.Name, Is.Not.EqualTo(targetConcurrentUser.Name));
                    Assert.That(detachedUser.Timestamp, Is.Not.EqualTo(targetConcurrentUser.Timestamp));
                });
            }

            if (!_db.TryOpenUnitOfWork(out ctx))
            {
                Assert.Fail();
                return;
            }

            using (ctx)
            {
                detachedUser = ctx.Merge(users[0]);
                var targetUser = ctx.Query<User>().Single(u => users[0].Id == u.Id);
                Assert.Multiple(() =>
                {
                    Assert.That(detachedUser.Name, Is.EqualTo(targetUser.Name));
                    Assert.That(detachedUser.Timestamp, Is.EqualTo(targetUser.Timestamp));
                });
            }
        }
        [Test]
        public void Basic_VersionIncrement_Merge_Test()
        {
            (var users, _, _) = DomainsHelper.GenerateRelativeDomainData();
            if (!_db.TryOpenUnitOfWork(out var ctx))
            {
                Assert.Fail();
                return;
            }
            using (ctx)
            {
                users = (List<User>)ctx.MergeMany(users);
                ctx.Commit();
            }

            var detachedUser = users[0];
            detachedUser.Name = "Incognito";
            Thread.Sleep(1500);
            if (!_db.TryOpenUnitOfWork(out ctx))
            {
                Assert.Fail();
                return;
            }

            using (ctx)
            {
                var targetConcurrentUser = ctx.Query<User>()
                                              .Single(u => users[0].Id == u.Id);
                targetConcurrentUser.Name = "ConcurrentIncognito";
                targetConcurrentUser = ctx.Merge(targetConcurrentUser);
                ctx.Commit();

                Assert.Multiple(() =>
                {
                    Assert.That(detachedUser.Name, Is.Not.EqualTo(targetConcurrentUser.Name));
                    Assert.That(detachedUser.Timestamp, Is.Not.EqualTo(targetConcurrentUser.Timestamp));
                });
            }

            if (!_db.TryOpenUnitOfWork(out ctx))
            {
                Assert.Fail();
                return;
            }

            using (ctx)
            {
                var targetUser = ctx.Query<User>().Single(u => users[0].Id == u.Id);
                Assert.Multiple(() =>
                {
                    Assert.That(detachedUser.Name, Is.Not.EqualTo(targetUser.Name));
                    Assert.That(detachedUser.Timestamp, Is.Not.EqualTo(targetUser.Timestamp));
                });
                Assert.Throws<StaleObjectStateException>(() => detachedUser = ctx.Merge(detachedUser));
            }
        }
        [TestCase(5)]
        public async Task Concurrency_AccessTest(int concurrencyLimit)
        {
            var tasks = Enumerable
                .Range(1, concurrencyLimit)
                .Select(i =>
                    Task.Run(() =>
                    {
                        using var ctx = _db.OpenUnitOfWork();
                        ctx.Merge(new User { Name = $"Incognito{i}" });
                        ctx.Commit();
                    })
                );

            await Task.WhenAll(tasks);

            if (!_db.TryOpenUnitOfWork(out var ctx))
            {
                Assert.Fail();
                return;
            }

            using (ctx)
            {
                Assert.That(ctx.Query<User>().ToList(), Has.Count.EqualTo(5));
            }
        }
        [TestCase(5)]
        public async Task Concurrency_OptimisticLockWithinUOWBoundaries_Test(int concurrencyLimit)
        {
            (var users, _, _) = DomainsHelper.GenerateRelativeDomainData();

            if (!_db.TryOpenUnitOfWork(out var ctx))
            {
                Assert.Fail();
                return;
            }
            using (ctx)
            {
                await ctx.MergeManyAsync(users);
                await ctx.CommitAsync();
            }

            var targetId = users[^1].Id;
            var s = DateTime.Now;
            var tasks = Enumerable
                .Range(1, concurrencyLimit)
                .Select(i =>
                    Task.Run(() =>
                    {
                        // optimistic concurrency in the example below 
                        // within the bounds of the ISession 
                        var success = true;

                        Thread.Sleep(new Random().Next(1, concurrencyLimit) * 100);
                        TestContext.WriteLine($"{DateTime.Now.Subtract(s).TotalMilliseconds:f0} ms\tuser:{i}\tstart");
                        using var ctx = _db.OpenUnitOfWork();
                        var toEdit = ctx.Query<User>().Single(u => u.Id == targetId);

                        Thread.Sleep(new Random().Next(concurrencyLimit, concurrencyLimit ^ 2) * 1000);
                        TestContext.WriteLine($"{DateTime.Now.Subtract(s).TotalMilliseconds:f0} ms\tuser:{i}\tflush");
                        toEdit.Name = $"HELLO WORLD FROM user{i}";

                        try
                        {
                            ctx.Merge(toEdit);
                            ctx.Commit();
                        }
                        catch (StaleObjectStateException)
                        {
                            success = false;
                        }

                        TestContext.WriteLine($"{DateTime.Now.Subtract(s).TotalMilliseconds:f0} ms\tuser:{i}\tend succeeded:{success}");
                        return success;
                    })
                );

            var results = await Task.WhenAll(tasks);
            Assert.That(results.Count(succeeded => succeeded), Is.EqualTo(1));
        }
        [TestCase(5)]
        public async Task Concurrency_OptimisticLockOutsideUOWBoundaries_Test(int concurrencyLimit)
        {
            (var users, _, _) = DomainsHelper.GenerateRelativeDomainData();

            if (!_db.TryOpenUnitOfWork(out var ctx))
            {
                Assert.Fail();
                return;
            }
            using (ctx)
            {
                await ctx.MergeManyAsync(users);
                await ctx.CommitAsync();
            }

            var targetId = users[^1].Id;
            var s = DateTime.Now;
            var tasks = Enumerable
                .Range(1, concurrencyLimit)
                .Select(i =>
                    Task.Run(() =>
                    {
                        // optimistic concurrency in the example below 
                        // outside of the bounds of the ISession 
                        var success = true;

                        Thread.Sleep(new Random().Next(1, concurrencyLimit) * 100);
                        TestContext.WriteLine($"{DateTime.Now.Subtract(s).TotalMilliseconds:f0} ms\tuser:{i}\tstart");
                        User toEdit = null!;
                        using (var ctx = _db.OpenUnitOfWork())
                        {
                            toEdit = ctx.Query<User>().Single(u => u.Id == targetId);
                        }

                        Thread.Sleep(new Random().Next(concurrencyLimit, concurrencyLimit ^ 2) * 1000);
                        TestContext.WriteLine($"{DateTime.Now.Subtract(s).TotalMilliseconds:f0} ms\tuser:{i}\tflush");
                        toEdit.Name = $"HELLO WORLD FROM user{i}";

                        try
                        {
                            using var ctx = _db.OpenUnitOfWork();
                            ctx.Merge(toEdit);
                            ctx.Commit();
                        }
                        catch (StaleObjectStateException)
                        {
                            success = false;
                        }

                        TestContext.WriteLine($"{DateTime.Now.Subtract(s).TotalMilliseconds:f0} ms\tuser:{i}\tend succeeded:{success}");
                        return success;
                    })
                );

            var results = await Task.WhenAll(tasks);
            Assert.That(results.Count(succeeded => succeeded), Is.EqualTo(1));
        }
    }
}
